using System;
using System.Collections.Generic;
using System.Linq;
using CrystalRadio.Audio;
using CrystalRadio.Services;
using CrystalRadio.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CrystalRadio;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;

    private const string CommandName = "/cradio";

    public Configuration Configuration { get; init; }
    public IRadioService RadioService { get; init; }
    public readonly WindowSystem WindowSystem = new("CrystalRadio");

    private AudioPlayer AudioPlayer { get; init; }
    private MainWindow MainWindow { get; init; }
    private ConfigWindow ConfigWindow { get; init; }
    private HonorificBridge HonorificBridge { get; init; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        EnsureDefaultEqPresets();
        EnsureDefaultQuickCategories();

        AudioPlayer = new AudioPlayer();
        AudioPlayer.SetCrossfadeEnabled(Configuration.EnableCrossfade);
        AudioPlayer.SetCrossfadeDuration(Configuration.CrossfadeDurationMs);

        RadioService = new RadioController(AudioPlayer, Configuration);

        RadioService.Volume = Math.Clamp(Configuration.SavedVolume, 0f, 1f);

        var savedEq = Configuration.SavedEqGains ?? Array.Empty<float>();
        var currentEq = AudioPlayer.GetEqGains();
        for (var i = 0; i < Math.Min(savedEq.Length, currentEq.Length); i++)
            AudioPlayer.SetEqGain(i, savedEq[i]);

        HonorificBridge = new HonorificBridge(RadioService, Configuration);
        MainWindow = new MainWindow(this, RadioService);
        ConfigWindow = new ConfigWindow(this, Configuration, RadioService);

        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(ConfigWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open CrystalRadio.\nUse /cradio or /cradio config."
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;

        WindowSystem.RemoveAllWindows();

        HonorificBridge.Dispose();
        MainWindow.Dispose();
        ConfigWindow.Dispose();

        if (RadioService is IDisposable disposable)
            disposable.Dispose();

        AudioPlayer.Dispose();
        CommandManager.RemoveHandler(CommandName);
    }

    private void OnCommand(string command, string args)
    {
        if (args.Equals("config", StringComparison.OrdinalIgnoreCase))
        {
            ToggleConfigUi();
            return;
        }

        ToggleMainUi();
    }

    public void ToggleMainUi() => MainWindow.Toggle();
    public void ToggleConfigUi() => ConfigWindow.Toggle();

    public float[] GetEqGains() => AudioPlayer.GetEqGains();

    public void SetEqGain(int bandIndex, float gainDb)
    {
        AudioPlayer.SetEqGain(bandIndex, gainDb);
        Configuration.SavedEqGains = AudioPlayer.GetEqGains().ToArray();
        Configuration.Save();
    }

    public void ResetEq()
    {
        AudioPlayer.ResetEq();
        Configuration.SavedEqGains = AudioPlayer.GetEqGains().ToArray();
        Configuration.Save();
    }

    public void ApplyEqPreset(string presetName)
    {
        var preset = Configuration.EqPresets.FirstOrDefault(x =>
            x.Name.Equals(presetName, StringComparison.OrdinalIgnoreCase));

        if (preset == null || preset.Gains == null)
            return;

        for (var i = 0; i < preset.Gains.Length; i++)
            AudioPlayer.SetEqGain(i, preset.Gains[i]);

        Configuration.SavedEqGains = AudioPlayer.GetEqGains().ToArray();
        Configuration.Save();
    }

    public void SaveCurrentEqAsPreset(string presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName))
            return;

        var existing = Configuration.EqPresets.FirstOrDefault(x =>
            x.Name.Equals(presetName, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.Gains = AudioPlayer.GetEqGains().ToArray();
        }
        else
        {
            Configuration.EqPresets.Add(new EqPresetConfig
            {
                Name = presetName.Trim(),
                Gains = AudioPlayer.GetEqGains().ToArray()
            });
        }

        Configuration.Save();
    }

    public void SaveVolume(float volume)
    {
        Configuration.SavedVolume = Math.Clamp(volume, 0f, 1f);
        Configuration.Save();
    }

    private void EnsureDefaultEqPresets()
    {
        var defaultPresets = new List<EqPresetConfig>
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

        var deduped = new List<EqPresetConfig>();

        foreach (var preset in Configuration.EqPresets ?? new List<EqPresetConfig>())
        {
            if (string.IsNullOrWhiteSpace(preset.Name))
                continue;

            if (deduped.Any(x => x.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)))
                continue;

            deduped.Add(preset);
        }

        foreach (var preset in defaultPresets)
        {
            if (deduped.Any(x => x.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)))
                continue;

            deduped.Add(preset);
        }

        Configuration.EqPresets = deduped;
        Configuration.Save();
    }

    private void EnsureDefaultQuickCategories()
    {
        var defaultCategories = new List<string>
    {
        "electronic",
        "rock",
        "jazz",
        "classical",
        "lofi",
        "ambient"
    };

        var deduped = new List<string>();

        foreach (var category in Configuration.QuickCategories ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(category))
                continue;

            var trimmed = category.Trim();

            if (deduped.Any(x => x.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                continue;

            deduped.Add(trimmed);
        }

        foreach (var category in defaultCategories)
        {
            if (deduped.Any(x => x.Equals(category, StringComparison.OrdinalIgnoreCase)))
                continue;

            deduped.Add(category);
        }

        Configuration.QuickCategories = deduped;
        Configuration.Save();
    }
}
