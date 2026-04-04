using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace CrystalRadio;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;

    public bool IsConfigWindowMovable { get; set; } = true;
    public int DefaultSearchLimit { get; set; } = 100;

    public List<string> FavoriteStationIds { get; set; } = new();
    public List<FavoriteStationConfig> FavoriteStations { get; set; } = new();
    public List<CustomStationConfig> CustomStations { get; set; } = new();
    public List<FavoriteStationConfig> CachedStations { get; set; } = new();
    public DateTime? CachedStationsUpdatedUtc { get; set; }
    public bool AllowInsecureHttpFallback { get; set; } = false;

    // Honorific integration
    public bool EnableHonorificIntegration { get; set; } = false;
    public bool HonorificShowPausedState { get; set; } = false;

    public bool HonorificEnablePromo { get; set; } = false;
    public string HonorificPromoText { get; set; } = "Listen on Crystal Radio";

    // Honorific TitleData uses Vector3? for color values.
    public Vector3? HonorificTitleColor { get; set; } = new Vector3(1.0f, 1.0f, 1.0f);

    // Optional outline/glow support if you want to expose it later.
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
