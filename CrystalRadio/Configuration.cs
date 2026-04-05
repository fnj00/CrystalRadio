using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace CrystalRadio;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 4;

    public bool IsConfigWindowMovable { get; set; } = true;
    public int DefaultSearchLimit { get; set; } = 100;

    public List<string> FavoriteStationIds { get; set; } = new();
    public List<FavoriteStationConfig> FavoriteStations { get; set; } = new();
    public List<CustomStationConfig> CustomStations { get; set; } = new();

    public List<FavoriteStationConfig> CachedStations { get; set; } = new();
    public DateTime? CachedStationsUpdatedUtc { get; set; }
    public bool AllowInsecureHttpFallback { get; set; } = false;

    public bool EnableAutoReconnect { get; set; } = true;
    public int AutoReconnectAttempts { get; set; } = 3;
    public int AutoReconnectDelayMs { get; set; } = 2500;
    public bool EnableStationFailover { get; set; } = true;

    public bool EnableCrossfade { get; set; } = true;
    public int CrossfadeDurationMs { get; set; } = 1500;

    public bool ShowMiniPlayerOverlay { get; set; } = false;
    public Vector2 MiniPlayerPosition { get; set; } = new(40, 40);

    public float SavedVolume { get; set; } = 0.5f;
    public float[] SavedEqGains { get; set; } = new float[] { 0f, 0f, 0f, 0f, 0f };

    public List<EqPresetConfig> EqPresets { get; set; } = new()
    {
        new EqPresetConfig
        {
            Name = "Flat",
            Gains = new float[] { 0f, 0f, 0f, 0f, 0f }
        },
        new EqPresetConfig
        {
            Name = "Bass Boost",
            Gains = new float[] { 4f, 2f, 0f, -1f, -1f }
        },
        new EqPresetConfig
        {
            Name = "Vocal Boost",
            Gains = new float[] { -1f, 1f, 2f, 2f, 1f }
        },
        new EqPresetConfig
        {
            Name = "Club",
            Gains = new float[] { 3f, 1f, -1f, 1f, 2f }
        }
    };

    public List<RecentStationConfig> RecentlyPlayedStations { get; set; } = new();

    public List<string> QuickCategories { get; set; } = new()
    {
        "electronic",
        "rock",
        "jazz",
        "classical",
        "lofi",
        "ambient"
    };

    public bool EnableHonorificIntegration { get; set; } = false;
    public bool HonorificShowPausedState { get; set; } = false;
    public bool HonorificEnablePromo { get; set; } = false;
    public string HonorificPromoText { get; set; } = "Listen on Crystal Radio";
    public Vector3? HonorificTitleColor { get; set; } = new Vector3(1.0f, 1.0f, 1.0f);
    public Vector3? HonorificGlowColor { get; set; } = null;

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}

[Serializable]
public class CustomStationConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string WebsiteUrl { get; set; } = string.Empty;
}

[Serializable]
public class FavoriteStationConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string? WebsiteUrl { get; set; }
    public bool IsCustom { get; set; }
    public string Source { get; set; } = "Radio Browser";
}

[Serializable]
public class RecentStationConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string? WebsiteUrl { get; set; }
    public bool IsCustom { get; set; }
    public string Source { get; set; } = "Radio Browser";
    public DateTime LastPlayedUtc { get; set; }
}

[Serializable]
public class EqPresetConfig
{
    public string Name { get; set; } = string.Empty;
    public float[] Gains { get; set; } = new float[] { 0f, 0f, 0f, 0f, 0f };
}
