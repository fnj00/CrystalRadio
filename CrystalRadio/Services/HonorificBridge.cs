using System;
using System.Threading;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json;

namespace CrystalRadio.Services;

internal sealed class HonorificBridge : IDisposable
{
    private const string HonorificNamespace = "Honorific";
    private const int HonorificMaxTitleLength = 32;
    private const int RotateIntervalMs = 10_000;
    private const string NoteIcon = "♪";
    private const string PlayingPrefix = "♪";
    private const string PausedPrefix = "♪";

    private static readonly TimeSpan HonorificDetectRetryInterval = TimeSpan.FromSeconds(5);

    private readonly IRadioService radioService;
    private readonly Configuration configuration;

    private readonly ICallGateSubscriber<(uint, uint)> apiVersion;
    private readonly ICallGateSubscriber<int, string, object> setCharacterTitle;
    private readonly ICallGateSubscriber<int, object> clearCharacterTitle;

    private Timer? rotateTimer;
    private bool honorificAvailable;
    private bool disposed;
    private DateTime lastHonorificDetectAttemptUtc = DateTime.MinValue;

    private string cachedStationName = string.Empty;
    private string cachedTrackMetadata = string.Empty;
    private string lastPublishedTitle = string.Empty;
    private DisplayMode currentDisplayMode = DisplayMode.Station;

    public HonorificBridge(IRadioService radioService, Configuration configuration)
    {
        this.radioService = radioService;
        this.configuration = configuration;

        apiVersion = Plugin.PluginInterface.GetIpcSubscriber<(uint, uint)>($"{HonorificNamespace}.ApiVersion");
        setCharacterTitle = Plugin.PluginInterface.GetIpcSubscriber<int, string, object>($"{HonorificNamespace}.SetCharacterTitle");
        clearCharacterTitle = Plugin.PluginInterface.GetIpcSubscriber<int, object>($"{HonorificNamespace}.ClearCharacterTitle");

        honorificAvailable = DetectHonorific();

        radioService.StationChanged += OnStationChanged;
        radioService.MetadataChanged += OnMetadataChanged;
        radioService.PlaybackStateChanged += OnPlaybackStateChanged;

        SeedFromService();
        QueueApply();
        QueueApply(TimeSpan.FromMilliseconds(750));
    }

    private bool DetectHonorific()
    {
        try
        {
            var version = apiVersion.InvokeFunc();
            Plugin.Log.Debug($"[HonorificBridge] Honorific API version detected: {version.Item1}.{version.Item2}");
            return version.Item1 >= 3;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[HonorificBridge] Honorific IPC not available: {ex.Message}");
            return false;
        }
    }

    private bool EnsureHonorificAvailable()
    {
        if (honorificAvailable)
            return true;

        var now = DateTime.UtcNow;
        if (now - lastHonorificDetectAttemptUtc < HonorificDetectRetryInterval)
            return false;

        lastHonorificDetectAttemptUtc = now;
        honorificAvailable = DetectHonorific();

        if (honorificAvailable)
            Plugin.Log.Debug("[HonorificBridge] Honorific became available after retry.");

        return honorificAvailable;
    }

    private void InvalidateHonorificAvailability(string reason, Exception ex)
    {
        honorificAvailable = false;
        Plugin.Log.Debug($"[HonorificBridge] {reason}: {ex.Message}");
    }

    private void SeedFromService()
    {
        var station = radioService.CurrentStation;
        cachedStationName = Normalize(station?.Name);
        cachedTrackMetadata = Normalize(station?.CurrentTrack);
    }

    private void OnStationChanged(object? sender, EventArgs e)
    {
        if (e is StationChangedEventArgs args)
            cachedStationName = Normalize(args.CurrentStation?.Name);
        else
            SeedFromService();

        if (radioService.CurrentState == PlaybackState.Stopped)
            cachedTrackMetadata = string.Empty;

        currentDisplayMode = configuration.HonorificEnablePromo ? DisplayMode.Promo : DisplayMode.Station;
        QueueApply();
    }

    private void OnMetadataChanged(object? sender, EventArgs e)
    {
        if (e is MetadataChangedEventArgs args)
        {
            if (args.Station != null)
                cachedStationName = Normalize(args.Station.Name);

            cachedTrackMetadata = Normalize(args.CurrentTrack);
            Plugin.Log.Debug($"[HonorificBridge] MetadataChanged track='{cachedTrackMetadata}'");
        }
        else
        {
            SeedFromService();
        }

        currentDisplayMode = configuration.HonorificEnablePromo ? DisplayMode.Promo : DisplayMode.Station;
        QueueApply();
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs e)
    {
        if (radioService.CurrentState == PlaybackState.Stopped)
        {
            cachedTrackMetadata = string.Empty;
            StopRotation();
            currentDisplayMode = DisplayMode.Station;
        }

        QueueApply();
    }

    private void QueueApply()
    {
        QueueApply(null);
    }

    private void QueueApply(TimeSpan? delay)
    {
        try
        {
            if (delay.HasValue)
                Plugin.Framework.RunOnTick(ApplyCurrentStateOnFrameworkThread, delay.Value);
            else
                Plugin.Framework.RunOnTick(ApplyCurrentStateOnFrameworkThread);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[HonorificBridge] Failed to queue apply: {ex.Message}");
        }
    }

    private void ApplyCurrentStateOnFrameworkThread()
    {
        if (!EnsureHonorificAvailable())
            return;

        if (!configuration.EnableHonorificIntegration)
        {
            StopRotation();
            PublishClearOnFrameworkThread();
            return;
        }

        var localPlayer = Plugin.ClientState.LocalPlayer;
        if (localPlayer == null)
            return;

        var station = radioService.CurrentStation;
        var state = radioService.CurrentState;

        if (station == null || state is PlaybackState.Stopped or PlaybackState.Error)
        {
            StopRotation();
            PublishClearOnFrameworkThread();
            return;
        }

        var stationName = Normalize(string.IsNullOrWhiteSpace(cachedStationName) ? station.Name : cachedStationName);
        var metadata = Normalize(cachedTrackMetadata);
        var parsed = ParseArtistAndTitle(metadata);
        var prefix = state == PlaybackState.Paused ? PausedPrefix : PlayingPrefix;

        Plugin.Log.Debug($"[HonorificBridge] Apply state={state} station='{stationName}' metadata='{metadata}' mode={currentDisplayMode}");

        if (state == PlaybackState.Paused)
        {
            StopRotation();

            if (configuration.HonorificShowPausedState)
                PublishTitleOnFrameworkThread(BuildPausedTitle(prefix, stationName, metadata));
            else
                PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));

            return;
        }

        if (state == PlaybackState.Loading)
        {
            StopRotation();
            PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));
            return;
        }

        StartRotation();

        switch (currentDisplayMode)
        {
            case DisplayMode.Promo:
                if (configuration.HonorificEnablePromo)
                    PublishTitleOnFrameworkThread(BuildPromoTitle(prefix));
                else
                    PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));
                break;

            case DisplayMode.Station:
                PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));
                break;

            case DisplayMode.SongTitle:
                if (!string.IsNullOrWhiteSpace(parsed.Title))
                    PublishTitleOnFrameworkThread(BuildSongTitle(prefix, parsed.Title));
                else
                    PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));
                break;

            case DisplayMode.Artist:
                if (!string.IsNullOrWhiteSpace(parsed.Artist))
                    PublishTitleOnFrameworkThread(BuildArtistTitle(prefix, parsed.Artist));
                else if (!string.IsNullOrWhiteSpace(parsed.Title))
                    PublishTitleOnFrameworkThread(BuildSongTitle(prefix, parsed.Title));
                else
                    PublishTitleOnFrameworkThread(BuildStationTitle(prefix, stationName));
                break;
        }
    }

    private void StartRotation()
    {
        if (rotateTimer != null)
            return;

        rotateTimer = new Timer(_ =>
        {
            try
            {
                Plugin.Framework.RunOnTick(() =>
                {
                    if (disposed)
                        return;

                    if (!EnsureHonorificAvailable() || !configuration.EnableHonorificIntegration)
                    {
                        StopRotation();
                        return;
                    }

                    if (Plugin.ClientState.LocalPlayer == null)
                        return;

                    if (radioService.CurrentState != PlaybackState.Playing)
                        return;

                    RotateMode();
                    ApplyCurrentStateOnFrameworkThread();
                });
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"[HonorificBridge] Rotation tick failed: {ex.Message}");
            }
        }, null, RotateIntervalMs, RotateIntervalMs);
    }

    private void StopRotation()
    {
        rotateTimer?.Dispose();
        rotateTimer = null;
    }

    private void RotateMode()
    {
        var parsed = ParseArtistAndTitle(cachedTrackMetadata);
        var hasTitle = !string.IsNullOrWhiteSpace(parsed.Title);
        var hasArtist = !string.IsNullOrWhiteSpace(parsed.Artist);
        var promoEnabled = configuration.HonorificEnablePromo;

        currentDisplayMode = currentDisplayMode switch
        {
            DisplayMode.Promo => DisplayMode.Station,
            DisplayMode.Station => hasTitle ? DisplayMode.SongTitle : (hasArtist ? DisplayMode.Artist : (promoEnabled ? DisplayMode.Promo : DisplayMode.Station)),
            DisplayMode.SongTitle => hasArtist ? DisplayMode.Artist : (promoEnabled ? DisplayMode.Promo : DisplayMode.Station),
            DisplayMode.Artist => promoEnabled ? DisplayMode.Promo : DisplayMode.Station,
            _ => promoEnabled ? DisplayMode.Promo : DisplayMode.Station
        };
    }

    private string BuildPausedTitle(string prefix, string stationName, string metadata)
    {
        var safeStation = string.IsNullOrWhiteSpace(stationName) ? "Radio" : stationName;
        var text = string.IsNullOrWhiteSpace(metadata) ? $"{prefix}{safeStation}" : $"{prefix}{safeStation} | {metadata}";
        return Truncate(text, HonorificMaxTitleLength);
    }

    private string BuildStationTitle(string prefix, string stationName)
    {
        var safeStation = string.IsNullOrWhiteSpace(stationName) ? "Radio" : stationName;
        return BuildWrappedTitle($"Station:{safeStation}", prefix);
    }

    private string BuildSongTitle(string prefix, string title)
    {
        var safeTitle = string.IsNullOrWhiteSpace(title) ? "Unknown Track" : title;
        return BuildWrappedTitle(safeTitle, prefix);
    }

    private string BuildArtistTitle(string prefix, string artist)
    {
        var safeArtist = string.IsNullOrWhiteSpace(artist) ? "Unknown Artist" : artist;
        return BuildWrappedTitle(safeArtist, prefix);
    }

    private string BuildPromoTitle(string prefix)
    {
        var text = string.IsNullOrWhiteSpace(configuration.HonorificPromoText)
            ? "Listen on Crystal Radio"
            : configuration.HonorificPromoText;

        return BuildWrappedTitle(text, prefix);
    }

    private string BuildWrappedTitle(string coreText, string prefix)
    {
        var wrapped = $"{prefix}{coreText}{NoteIcon}";

        if (wrapped.Length <= HonorificMaxTitleLength)
            return wrapped;

        var maxCoreLength = HonorificMaxTitleLength - (prefix.Length + NoteIcon.Length);
        if (maxCoreLength <= 0)
            return Truncate(wrapped, HonorificMaxTitleLength);

        var trimmedCore = coreText.Length > maxCoreLength ? coreText[..maxCoreLength] : coreText;
        return $"{prefix}{trimmedCore}{NoteIcon}";
    }

    private void PublishTitleOnFrameworkThread(string title)
    {
        if (!EnsureHonorificAvailable())
            return;

        var localPlayer = Plugin.ClientState.LocalPlayer;
        if (localPlayer == null)
            return;

        title = Truncate(title, HonorificMaxTitleLength);

        if (string.Equals(lastPublishedTitle, title, StringComparison.Ordinal))
            return;

        var payload = new HonorificTitleData
        {
            Title = title,
            IsPrefix = true,
            IsOriginal = false,
            Color = configuration.HonorificTitleColor,
            Glow = configuration.HonorificGlowColor
        };

        try
        {
            var json = JsonConvert.SerializeObject(payload);
            setCharacterTitle.InvokeAction(localPlayer.ObjectIndex, json);
            lastPublishedTitle = title;
            Plugin.Log.Debug($"[HonorificBridge] Published title: {json}");
        }
        catch (Exception ex)
        {
            InvalidateHonorificAvailability("Failed to publish title", ex);
        }
    }

    private void PublishClearOnFrameworkThread()
    {
        if (!EnsureHonorificAvailable())
            return;

        var localPlayer = Plugin.ClientState.LocalPlayer;
        if (localPlayer == null)
            return;

        if (string.IsNullOrEmpty(lastPublishedTitle))
            return;

        try
        {
            clearCharacterTitle.InvokeAction(localPlayer.ObjectIndex);
            lastPublishedTitle = string.Empty;
        }
        catch (Exception ex)
        {
            InvalidateHonorificAvailability("Failed to clear title", ex);
        }
    }

    private static (string Artist, string Title) ParseArtistAndTitle(string metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
            return (string.Empty, string.Empty);

        string[] separators = { " - ", " – ", " — ", " | ", " : " };

        foreach (var sep in separators)
        {
            var idx = metadata.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0 && idx < metadata.Length - sep.Length)
            {
                var left = metadata[..idx].Trim();
                var right = metadata[(idx + sep.Length)..].Trim();

                if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
                    return (left, right);
            }
        }

        return (string.Empty, metadata.Trim());
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return string.Join(" ", value.Split((char[])null!, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            return value;

        return value[..maxLength];
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        radioService.StationChanged -= OnStationChanged;
        radioService.MetadataChanged -= OnMetadataChanged;
        radioService.PlaybackStateChanged -= OnPlaybackStateChanged;

        StopRotation();

        try
        {
            Plugin.Framework.RunOnTick(() =>
            {
                try
                {
                    PublishClearOnFrameworkThread();
                }
                catch (Exception ex)
                {
                    Plugin.Log.Debug($"[HonorificBridge] Failed to clear during dispose: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[HonorificBridge] Failed to queue dispose clear: {ex.Message}");
        }
    }

    private enum DisplayMode
    {
        Promo,
        Station,
        SongTitle,
        Artist
    }
}
