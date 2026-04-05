using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using CrystalRadio.Services;
using RadioPlaybackState = CrystalRadio.Services.PlaybackState;

namespace CrystalRadio.Windows;

public class MainWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly IRadioService radioService;

    private string searchQuery = string.Empty;
    private string previousSearchQuery = string.Empty;
    private bool stationsLoaded;
    private string loadingMessage = "Loading stations...";
    private List<RadioStation> displayedStations = new();
    private bool isSearching;
    private DateTime lastSearchTime = DateTime.MinValue;
    private const int SearchDebounceMs = 500;

    private readonly Dictionary<string, IDalamudTextureWrap?> imageCache = new();

    private string favoriteSearchQuery = string.Empty;
    private string previousFavoriteSearchQuery = string.Empty;
    private List<RadioStation> displayedFavorites = new();
    private bool isSearchingFavorites;
    private DateTime lastFavoriteSearchTime = DateTime.MinValue;

    private string infoBanner = string.Empty;
    private bool showInfoBanner;
    private string selectedCategory = string.Empty;
    private string newPresetName = string.Empty;
    private int selectedPresetIndex = 0;
    private bool showEqControls = false;
    private bool miniViewMode = false;

    private Vector2 fullViewSize = new(700, 500);
    private Vector2 miniViewSize = new(500, 170);
    private Vector2? pendingWindowSize = null;

    private readonly string[] eqLabels =
    {
        "Bass (64 Hz)",
        "Low Mid (250 Hz)",
        "Mid (1 kHz)",
        "High Mid (4 kHz)",
        "Treble (12 kHz)"
    };

    private float[] eqGains = { 0f, 0f, 0f, 0f, 0f };

    public MainWindow(Plugin plugin, IRadioService radioService)
        : base("Crystal Radio##MainWindow", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        UpdateSizeConstraints();

        this.plugin = plugin;
        this.radioService = radioService;

        Size = fullViewSize;
        SizeCondition = ImGuiCond.FirstUseEver;

        var gains = plugin.GetEqGains();
        if (gains.Length == eqGains.Length)
            eqGains = gains;

        radioService.ErrorOccurred += OnRadioError;

        LoadStations();
    }

    public void Dispose()
    {
        radioService.ErrorOccurred -= OnRadioError;

        foreach (var texture in imageCache.Values.OfType<IDalamudTextureWrap>())
            texture?.Dispose();

        imageCache.Clear();
    }

    public override void Draw()
    {
        if (pendingWindowSize.HasValue)
        {
            ImGui.SetWindowSize(pendingWindowSize.Value, ImGuiCond.Always);
            pendingWindowSize = null;
        }

        if (!stationsLoaded)
        {
            ImGui.TextUnformatted(loadingMessage);
            return;
        }

        DrawInfoBanner();
        DrawTopBar();
        ImGui.Spacing();

        if (miniViewMode)
        {
            DrawMiniView();
            return;
        }

        DrawPlaybackControls();
        ImGui.Spacing();
        DrawEqSection();
        ImGui.Spacing();
        DrawVolumeControl();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawStationList();
    }

    private async void LoadStations()
    {
        loadingMessage = "Loading stations...";
        stationsLoaded = false;

        try
        {
            await radioService.LoadStationsAsync();

            displayedStations = radioService.Stations
                .OrderByDescending(s => s.IsFavorite)
                .ThenBy(s => s.Name)
                .ToList();

            displayedFavorites = radioService.FavoriteStations
                .OrderBy(s => s.Name)
                .Take(100)
                .ToList();

            stationsLoaded = true;

            if (plugin.Configuration.CachedStationsUpdatedUtc.HasValue)
            {
                infoBanner = $"Stations ready. Cache updated {plugin.Configuration.CachedStationsUpdatedUtc.Value.ToLocalTime():g}.";
                showInfoBanner = true;
            }
        }
        catch (Exception ex)
        {
            stationsLoaded = true;
            displayedStations = radioService.Stations.ToList();
            displayedFavorites = radioService.FavoriteStations.ToList();

            infoBanner = $"Station directory unavailable. {ex.Message}";
            showInfoBanner = true;
        }
    }

    private void OnRadioError(object? sender, ErrorEventArgs args)
    {
        infoBanner = args.Message;
        showInfoBanner = true;
    }

    private void DrawInfoBanner()
    {
        if (!showInfoBanner || string.IsNullOrWhiteSpace(infoBanner))
            return;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.20f, 0.18f, 0.10f, 1f));
        using var child = ImRaii.Child("InfoBanner", new Vector2(0, 52), true);
        ImGui.PopStyleColor();

        if (!child.Success)
            return;

        ImGui.TextWrapped(infoBanner);

        ImGui.SameLine();
        if (ImGui.Button("Retry"))
            LoadStations();

        ImGui.SameLine();
        if (ImGui.Button("Dismiss"))
            showInfoBanner = false;
    }

    private void DrawTopBar()
    {
        if (ImGui.Button("Settings"))
            plugin.ToggleConfigUi();

        ImGui.SameLine();

        var viewLabel = miniViewMode ? "Switch to Full View" : "Switch to Mini View";
        if (ImGui.Button(viewLabel))
        {
            if (!miniViewMode)
            {
                fullViewSize = ImGui.GetWindowSize();
                miniViewMode = true;
                pendingWindowSize = miniViewSize;
            }
            else
            {
                miniViewSize = ImGui.GetWindowSize();
                miniViewMode = false;
                pendingWindowSize = fullViewSize;
            }

            UpdateSizeConstraints();
        }
    }

    private void DrawPlaybackControls()
    {
        var currentStation = radioService.CurrentStation;
        var isPlaying = radioService.CurrentState == RadioPlaybackState.Playing;
        var isPaused = radioService.CurrentState == RadioPlaybackState.Paused;

        ImGui.TextUnformatted("Now Playing:");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0, 1, 0, 1), currentStation?.Name ?? "Nothing");

        if (currentStation?.CurrentTrack != null)
        {
            ImGui.TextUnformatted("Track:");
            ImGui.SameLine();
            ImGui.TextColored(
                new Vector4(0.7f, 0.7f, 1f, 1f),
                string.IsNullOrWhiteSpace(currentStation.CurrentTrack) ? "Unknown Track" : currentStation.CurrentTrack);
        }

        ImGui.Spacing();

        if (ImGui.Button("Play", new Vector2(100, 0)) && currentStation != null && !isPlaying)
        {
            if (isPaused)
                radioService.Resume();
            else
                _ = radioService.PlayStationAsync(currentStation);
        }

        ImGui.SameLine();

        if (ImGui.Button("Pause", new Vector2(100, 0)) && isPlaying)
            radioService.Pause();

        ImGui.SameLine();

        if (ImGui.Button("Stop", new Vector2(100, 0)) && radioService.CurrentState != RadioPlaybackState.Stopped)
            radioService.Stop();

        DrawCurrentStationIcon();
    }

    private void DrawCurrentStationIcon()
    {
        var currentStation = radioService.CurrentStation;
        if (currentStation == null || string.IsNullOrWhiteSpace(currentStation.IconUrl))
            return;

        if (!imageCache.ContainsKey(currentStation.IconUrl))
        {
            LoadImageForStation(currentStation);
            return;
        }

        if (imageCache.TryGetValue(currentStation.IconUrl, out var texture) && texture != null)
        {
            ImGui.SameLine();
            ImGui.Image(texture.Handle, new Vector2(64, 64));
        }
    }

    private void DrawMiniView()
    {
        var station = radioService.CurrentStation;
        var track = station?.CurrentTrack;
        var isPlaying = radioService.CurrentState == RadioPlaybackState.Playing;
        var isPaused = radioService.CurrentState == RadioPlaybackState.Paused;
        var isFavorite = station?.IsFavorite ?? false;

        const float iconSize = 40f;
        const float buttonWidth = 34f;

        var drewIcon = false;
        if (station != null &&
            !string.IsNullOrWhiteSpace(station.IconUrl) &&
            imageCache.TryGetValue(station.IconUrl, out var texture) &&
            texture != null)
        {
            ImGui.Image(texture.Handle, new Vector2(iconSize, iconSize));
            drewIcon = true;
        }

        if (!drewIcon)
        {
            ImGui.BeginChild("MiniViewIconPlaceholder", new Vector2(iconSize, iconSize), true);
            ImGui.SetCursorPos(new Vector2(12, 10));
            ImGui.TextUnformatted("♪");
            ImGui.EndChild();
        }

        ImGui.SameLine();

        // Use the full remaining width on this line since controls are drawn below
        var availableWidth = Math.Max(100f, ImGui.GetContentRegionAvail().X - 8f);

        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(0.0f);

        ImGui.TextColored(
            new Vector4(0.90f, 1.00f, 0.90f, 1.00f),
            TruncateMiniPlayerTextByWidth(station?.Name ?? "Nothing Playing", availableWidth));

        var trackText = string.IsNullOrWhiteSpace(track)
            ? "No track metadata"
            : track;

        ImGui.TextDisabled(TruncateMiniPlayerTextByWidth(trackText, availableWidth));

        ImGui.PopTextWrapPos();
        ImGui.EndGroup();

        ImGui.Spacing();

        var playLabel = isPaused ? "▶##miniResume" : "▶##miniPlay";
        if (ImGui.Button(playLabel, new Vector2(buttonWidth, 0)))
        {
            if (station != null)
            {
                if (isPaused)
                    radioService.Resume();
                else if (!isPlaying)
                    _ = radioService.PlayStationAsync(station);
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(isPaused ? "Resume" : "Play");
            ImGui.EndTooltip();
        }

        ImGui.SameLine();

        if (ImGui.Button("II##miniPause", new Vector2(buttonWidth, 0)) && isPlaying)
            radioService.Pause();

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted("Pause");
            ImGui.EndTooltip();
        }

        ImGui.SameLine();

        if (ImGui.Button("■##miniStop", new Vector2(buttonWidth, 0)) &&
            radioService.CurrentState != RadioPlaybackState.Stopped)
        {
            radioService.Stop();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted("Stop");
            ImGui.EndTooltip();
        }

        ImGui.SameLine();

        var favoriteLabel = isFavorite ? "★##miniFav" : "☆##miniFav";
        if (ImGui.Button(favoriteLabel, new Vector2(buttonWidth, 0)) && station != null)
        {
            if (isFavorite)
                radioService.RemoveFavorite(station);
            else
                radioService.AddFavorite(station);

            RefreshFavoriteDisplay();
            RefreshStationDisplayIfNeeded();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(isFavorite ? "Remove Favorite" : "Add Favorite");
            ImGui.EndTooltip();
        }

        ImGui.SameLine();
        DrawMiniViewVolume();
    }

    private string TruncateMiniPlayerTextByWidth(string text, float maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "...";
        var result = text;

        while (result.Length > 0 && ImGui.CalcTextSize(result + ellipsis).X > maxWidth)
            result = result[..^1];

        return result.Length == 0 ? ellipsis : result + ellipsis;
    }

    private void DrawMiniViewVolume()
    {
        var volume = radioService.Volume * 100f;

        ImGui.SetNextItemWidth(120f);
        if (ImGui.SliderFloat("##MiniVolume", ref volume, 0f, 100f, "%.0f%%"))
        {
            var normalized = volume / 100f;
            radioService.Volume = normalized;
            plugin.SaveVolume(normalized);
        }
    }

    private void DrawEqSection()
    {
        var buttonLabel = showEqControls ? "Hide EQ Controls" : "Show EQ Controls";
        if (ImGui.Button(buttonLabel))
            showEqControls = !showEqControls;

        if (!showEqControls)
            return;

        ImGui.Spacing();
        DrawEqControls();
    }

    private void DrawEqControls()
    {
        ImGui.TextUnformatted("EQ");

        var presetNames = plugin.Configuration.EqPresets
            .Select(x => x.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (presetNames.Length > 0)
        {
            if (selectedPresetIndex >= presetNames.Length)
                selectedPresetIndex = 0;

            ImGui.SetNextItemWidth(220);
            if (ImGui.Combo("##EqPresetCombo", ref selectedPresetIndex, presetNames, presetNames.Length))
            {
                plugin.ApplyEqPreset(presetNames[selectedPresetIndex]);
                var gains = plugin.GetEqGains();
                if (gains.Length == eqGains.Length)
                    eqGains = gains;
            }

            ImGui.SameLine();

            if (ImGui.Button("Apply Preset"))
            {
                plugin.ApplyEqPreset(presetNames[selectedPresetIndex]);
                var gains = plugin.GetEqGains();
                if (gains.Length == eqGains.Length)
                    eqGains = gains;
            }
        }

        ImGui.SetNextItemWidth(220);
        ImGui.InputText("##NewPresetName", ref newPresetName, 128);

        ImGui.SameLine();
        if (ImGui.Button("Save Current as Preset"))
        {
            plugin.SaveCurrentEqAsPreset(newPresetName);
            newPresetName = string.Empty;
        }

        for (var i = 0; i < eqLabels.Length; i++)
        {
            var gain = eqGains[i];
            if (ImGui.SliderFloat($"##eq_{i}", ref gain, -12f, 12f, $"{eqLabels[i]}: %.1f dB"))
            {
                eqGains[i] = gain;
                plugin.SetEqGain(i, gain);
            }
        }

        if (ImGui.Button("Reset EQ"))
        {
            plugin.ResetEq();
            var gains = plugin.GetEqGains();
            if (gains.Length == eqGains.Length)
                eqGains = gains;
        }
    }

    private void DrawVolumeControl()
    {
        var volume = radioService.Volume * 100f;

        ImGui.TextUnformatted("Volume:");
        ImGui.SameLine();

        if (ImGui.SliderFloat("##Volume", ref volume, 0f, 100f, "%.0f%%"))
        {
            var normalized = volume / 100f;
            radioService.Volume = normalized;
            plugin.SaveVolume(normalized);
        }
    }

    private void DrawStationList()
    {
        using var tabBar = ImRaii.TabBar("StationTabs");
        if (!tabBar.Success)
            return;

        using (var stationsTab = ImRaii.TabItem("Stations"))
        {
            if (stationsTab.Success)
                DrawStationsTab();
        }

        using (var favoritesTab = ImRaii.TabItem("Favorites"))
        {
            if (favoritesTab.Success)
                DrawFavoritesTab();
        }

        using (var recentTab = ImRaii.TabItem("Recent"))
        {
            if (recentTab.Success)
                DrawRecentTab();
        }
    }

    private void DrawStationsTab()
    {
        DrawCategoryBar();

        ImGui.TextUnformatted("Search:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);

        if (ImGui.InputText("##SearchStations", ref searchQuery, 256))
        {
            if (searchQuery != previousSearchQuery)
                lastSearchTime = DateTime.UtcNow;
        }

        if ((DateTime.UtcNow - lastSearchTime).TotalMilliseconds >= SearchDebounceMs &&
            searchQuery != previousSearchQuery &&
            !isSearching)
        {
            previousSearchQuery = searchQuery;
            PerformAsyncSearch(searchQuery);
        }

        ImGui.Spacing();

        var stationCount = displayedStations.Count;
        var statusText = isSearching ? "Available Stations (Searching...)" : $"Available Stations ({stationCount})";
        ImGui.TextUnformatted(statusText);

        using var child = ImRaii.Child("StationListChild", Vector2.Zero, true);
        if (!child.Success)
            return;

        foreach (var station in displayedStations.ToList())
            DrawStationItem(station, false);
    }

    private void DrawFavoritesTab()
    {
        ImGui.TextUnformatted("Search:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);

        if (ImGui.InputText("##SearchFavorites", ref favoriteSearchQuery, 256))
        {
            if (favoriteSearchQuery != previousFavoriteSearchQuery)
                lastFavoriteSearchTime = DateTime.UtcNow;
        }

        if ((DateTime.UtcNow - lastFavoriteSearchTime).TotalMilliseconds >= SearchDebounceMs &&
            favoriteSearchQuery != previousFavoriteSearchQuery &&
            !isSearchingFavorites)
        {
            previousFavoriteSearchQuery = favoriteSearchQuery;
            PerformAsyncFavoriteSearch(favoriteSearchQuery);
        }

        ImGui.Spacing();

        var favoriteCount = displayedFavorites.Count;
        var statusText = isSearchingFavorites ? "Favorite Stations (Searching...)" : $"Favorite Stations ({favoriteCount})";
        ImGui.TextUnformatted(statusText);

        using var child = ImRaii.Child("FavoriteListChild", Vector2.Zero, true);
        if (!child.Success)
            return;

        foreach (var station in displayedFavorites.ToList())
            DrawStationItem(station, true);
    }

    private void DrawRecentTab()
    {
        var recentStations = radioService.RecentlyPlayed.ToList();

        ImGui.TextUnformatted($"Recently Played ({recentStations.Count})");
        ImGui.Spacing();

        using var child = ImRaii.Child("RecentListChild", Vector2.Zero, true);
        if (!child.Success)
            return;

        foreach (var station in recentStations)
            DrawStationItem(station, false);
    }

    private void DrawCategoryBar()
    {
        ImGui.TextUnformatted("Categories:");
        ImGui.SameLine();

        var categories = plugin.Configuration.QuickCategories
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            var isSelected = string.Equals(selectedCategory, category, StringComparison.OrdinalIgnoreCase);

            if (isSelected)
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.5f, 0.8f, 1f));

            if (ImGui.Button(category))
            {
                selectedCategory = category;
                _ = LoadCategoryAsync(category);
            }

            if (isSelected)
                ImGui.PopStyleColor();

            if (i < categories.Count - 1)
                ImGui.SameLine();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear Category"))
        {
            selectedCategory = string.Empty;
            displayedStations = radioService.Stations
                .OrderByDescending(s => s.IsFavorite)
                .ThenBy(s => s.Name)
                .ToList();
        }
    }

    private async Task LoadCategoryAsync(string category)
    {
        isSearching = true;

        try
        {
            displayedStations = await radioService.GetStationsByCategoryAsync(category, plugin.Configuration.DefaultSearchLimit);
        }
        catch (Exception ex)
        {
            infoBanner = $"Failed to load category '{category}': {ex.Message}";
            showInfoBanner = true;
        }
        finally
        {
            isSearching = false;
        }
    }

    private void PerformAsyncFavoriteSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            displayedFavorites = radioService.FavoriteStations.Take(100).ToList();
            isSearchingFavorites = false;
            return;
        }

        isSearchingFavorites = true;

        try
        {
            var lowerQuery = query.ToLowerInvariant();

            displayedFavorites = radioService.FavoriteStations
                .Where(s =>
                    s.Name.ToLowerInvariant().Contains(lowerQuery) ||
                    s.Genre.ToLowerInvariant().Contains(lowerQuery) ||
                    s.Country.ToLowerInvariant().Contains(lowerQuery))
                .Take(100)
                .ToList();
        }
        catch
        {
            displayedFavorites = new List<RadioStation>();
        }
        finally
        {
            isSearchingFavorites = false;
        }
    }

    private async void PerformAsyncSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            displayedStations = radioService.Stations
                .OrderByDescending(s => s.IsFavorite)
                .ThenBy(s => s.Name)
                .ToList();
            isSearching = false;
            return;
        }

        isSearching = true;

        try
        {
            displayedStations = await radioService.SearchStationsAsync(query, plugin.Configuration.DefaultSearchLimit);
        }
        catch
        {
            displayedStations = new List<RadioStation>();
        }
        finally
        {
            isSearching = false;
        }
    }

    private void DrawStationItem(RadioStation station, bool inFavoritesTab)
    {
        var isCurrentStation = radioService.CurrentStation?.Id == station.Id;
        var isFavorite = station.IsFavorite;

        ImGui.PushID(station.Id);

        if (isCurrentStation)
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.5f, 0.2f, 1f));

        var starButtonWidth = 40f;
        var stationButtonWidth = Math.Max(1f, ImGui.GetContentRegionAvail().X - starButtonWidth - ImGui.GetStyle().ItemSpacing.X);
        var stationLabel = $"{(isFavorite ? "★" : " ")} {station.Name}";

        if (ImGui.Button(stationLabel, new Vector2(stationButtonWidth, 0)))
            _ = radioService.PlayStationAsync(station);

        var isStationHovered = ImGui.IsItemHovered();

        if (isCurrentStation)
            ImGui.PopStyleColor();

        ImGui.SameLine();

        if (isFavorite)
        {
            if (ImGui.Button("★##favorite", new Vector2(starButtonWidth, 0)))
            {
                radioService.RemoveFavorite(station);
                RefreshFavoriteDisplay();

                if (inFavoritesTab)
                {
                    if (!string.IsNullOrWhiteSpace(favoriteSearchQuery))
                        PerformAsyncFavoriteSearch(favoriteSearchQuery);
                }
                else
                {
                    RefreshStationDisplayIfNeeded();
                }
            }
        }
        else
        {
            if (ImGui.Button("☆##favorite", new Vector2(starButtonWidth, 0)))
            {
                radioService.AddFavorite(station);
                RefreshFavoriteDisplay();

                if (inFavoritesTab)
                {
                    if (!string.IsNullOrWhiteSpace(favoriteSearchQuery))
                        PerformAsyncFavoriteSearch(favoriteSearchQuery);
                }
                else
                {
                    RefreshStationDisplayIfNeeded();
                }
            }
        }

        if (isStationHovered)
        {
            ImGui.BeginTooltip();

            ImGui.TextUnformatted(station.Name);

            if (!string.IsNullOrWhiteSpace(station.Source))
                ImGui.TextDisabled($"Source: {station.Source}");

            if (!string.IsNullOrWhiteSpace(station.Genre))
                ImGui.TextDisabled($"Genre: {station.Genre}");

            if (!string.IsNullOrWhiteSpace(station.Country) || !string.IsNullOrWhiteSpace(station.Language))
            {
                var location = $"{station.Country}";
                if (!string.IsNullOrWhiteSpace(station.Language))
                    location += $" - {station.Language}";

                ImGui.TextDisabled(location);
            }

            if (!string.IsNullOrWhiteSpace(station.Description))
            {
                ImGui.Separator();
                ImGui.TextWrapped(station.Description);
            }

            ImGui.EndTooltip();
        }

        ImGui.PopID();
    }

    private void RefreshFavoriteDisplay()
    {
        if (string.IsNullOrWhiteSpace(favoriteSearchQuery))
        {
            displayedFavorites = radioService.FavoriteStations
                .OrderBy(s => s.Name)
                .Take(100)
                .ToList();
        }
        else
        {
            PerformAsyncFavoriteSearch(favoriteSearchQuery);
        }
    }

    private void RefreshStationDisplayIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(searchQuery))
        {
            displayedStations = radioService.Stations
                .OrderByDescending(s => s.IsFavorite)
                .ThenBy(s => s.Name)
                .ToList();
        }
    }

    private void LoadImageForStation(RadioStation station)
    {
        if (string.IsNullOrEmpty(station.IconUrl))
            return;

        if (!imageCache.ContainsKey(station.IconUrl))
            LoadImageAsyncForStation(station);
    }

    private async void LoadImageAsyncForStation(RadioStation station)
    {
        if (string.IsNullOrEmpty(station.IconUrl))
            return;

        try
        {
            using var httpClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var imageData = await httpClient.GetByteArrayAsync(station.IconUrl);

            if (imageData == null || imageData.Length == 0)
            {
                imageCache[station.IconUrl] = null;
                return;
            }

            var texture = await Plugin.TextureProvider.CreateFromImageAsync(
                new ReadOnlyMemory<byte>(imageData),
                $"CrystalRadio_{station.Id}");

            imageCache[station.IconUrl] = texture;
        }
        catch
        {
            imageCache[station.IconUrl] = null;
        }
    }

    private static string TruncateMiniPlayerText(string text, int maxLength = 50)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return text.Length <= maxLength
            ? text
            : text[..Math.Max(0, maxLength - 3)] + "...";
    }

    private void UpdateSizeConstraints()
    {
        SizeConstraints = miniViewMode
            ? new WindowSizeConstraints
            {
                MinimumSize = new Vector2(260, 120),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
            }
            : new WindowSizeConstraints
            {
                MinimumSize = new Vector2(420, 140),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
            };
    }
}
