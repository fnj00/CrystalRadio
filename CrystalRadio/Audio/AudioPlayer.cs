using System;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using CrystalRadio.Audio;

namespace CrystalRadio.Audio;

public class AudioPlayer : IAudioPlayer, IDisposable
{
    private IWavePlayer? _wavePlayer;
    private HttpStreamingPlayer? _streamingPlayer;
    private EqualizerSampleProvider? _equalizer;
    private GainSampleProvider? _gainProvider;

    private float _volume = 0.5f;
    private bool _disposed;

    private bool _crossfadeEnabled;
    private int _crossfadeDurationMs = 1500;
    private CancellationTokenSource? _fadeCts;

    private readonly EqualizerBand[] _eqBands =
    {
        new() { Frequency = 64f, Bandwidth = 0.8f, Gain = 0f },
        new() { Frequency = 250f, Bandwidth = 0.8f, Gain = 0f },
        new() { Frequency = 1000f, Bandwidth = 0.8f, Gain = 0f },
        new() { Frequency = 4000f, Bandwidth = 0.8f, Gain = 0f },
        new() { Frequency = 12000f, Bandwidth = 0.8f, Gain = 0f },
    };

    public AudioPlayer()
    {
        InitializePlayer();
    }

    private void InitializePlayer()
    {
        _wavePlayer = new WaveOutEvent();
    }

    public void SetCrossfadeEnabled(bool enabled)
    {
        _crossfadeEnabled = enabled;
    }

    public void SetCrossfadeDuration(int durationMs)
    {
        _crossfadeDurationMs = Math.Max(0, durationMs);
    }

    public async Task<bool> PlayAsync(string streamUrl)
    {
        try
        {
            CancelFade();

            if (!_crossfadeEnabled || _streamingPlayer == null || _wavePlayer == null || _wavePlayer.PlaybackState != NAudio.Wave.PlaybackState.Playing)
            {
                StopInternal();

                _streamingPlayer = new HttpStreamingPlayer(streamUrl);
                var sampleProvider = _streamingPlayer.ToSampleProvider();

                _gainProvider = new GainSampleProvider(sampleProvider)
                {
                    Gain = _volume
                };

                _equalizer = new EqualizerSampleProvider(_gainProvider, _eqBands);

                _wavePlayer ??= new WaveOutEvent();
                _wavePlayer.Init(_equalizer);
                _wavePlayer.Volume = 1.0f;
                _wavePlayer.Play();

                return true;
            }

            // Crossfade path
            var oldWavePlayer = _wavePlayer;
            var oldStreamingPlayer = _streamingPlayer;

            var newWavePlayer = new WaveOutEvent();
            var newStreamingPlayer = new HttpStreamingPlayer(streamUrl);
            var newSampleProvider = newStreamingPlayer.ToSampleProvider();

            var newGainProvider = new GainSampleProvider(newSampleProvider)
            {
                Gain = 0f
            };

            var newEqualizer = new EqualizerSampleProvider(newGainProvider, CloneBands(_eqBands));

            newWavePlayer.Init(newEqualizer);
            newWavePlayer.Volume = 1.0f;
            newWavePlayer.Play();

            _fadeCts = new CancellationTokenSource();
            var token = _fadeCts.Token;

            var steps = 15;
            var stepDelay = Math.Max(10, _crossfadeDurationMs / steps);

            for (var i = 1; i <= steps; i++)
            {
                token.ThrowIfCancellationRequested();

                var t = i / (float)steps;

                if (_gainProvider != null)
                    _gainProvider.Gain = _volume * (1f - t);

                newGainProvider.Gain = _volume * t;

                await Task.Delay(stepDelay, token);
            }

            oldWavePlayer.Stop();
            oldWavePlayer.Dispose();
            oldStreamingPlayer.Dispose();

            _wavePlayer = newWavePlayer;
            _streamingPlayer = newStreamingPlayer;
            _gainProvider = newGainProvider;
            _equalizer = newEqualizer;

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"Error starting playback: {ex.Message}");
            StopInternal();
            return false;
        }
    }

    public void Stop()
    {
        StopInternal();
    }

    public void Pause()
    {
        _wavePlayer?.Pause();
    }

    public void Resume()
    {
        _wavePlayer?.Play();
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0f, 1f);

        if (_gainProvider != null)
            _gainProvider.Gain = _volume;
    }

    public float[] GetEqGains()
    {
        var gains = new float[_eqBands.Length];
        for (var i = 0; i < _eqBands.Length; i++)
            gains[i] = _eqBands[i].Gain;

        return gains;
    }

    public void SetEqGain(int bandIndex, float gainDb)
    {
        if (bandIndex < 0 || bandIndex >= _eqBands.Length)
            return;

        _eqBands[bandIndex].Gain = gainDb;
        _equalizer?.Update();
    }

    public void ResetEq()
    {
        for (var i = 0; i < _eqBands.Length; i++)
            _eqBands[i].Gain = 0f;

        _equalizer?.Update();
    }

    private void StopInternal()
    {
        CancelFade();

        try
        {
            _wavePlayer?.Stop();
        }
        catch
        {
        }

        _streamingPlayer?.Dispose();
        _streamingPlayer = null;

        _wavePlayer?.Dispose();
        _wavePlayer = null;

        _gainProvider = null;
        _equalizer = null;

        if (!_disposed)
            InitializePlayer();
    }

    private void CancelFade()
    {
        _fadeCts?.Cancel();
        _fadeCts?.Dispose();
        _fadeCts = null;
    }

    private static EqualizerBand[] CloneBands(EqualizerBand[] source)
    {
        var bands = new EqualizerBand[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            bands[i] = new EqualizerBand
            {
                Frequency = source[i].Frequency,
                Bandwidth = source[i].Bandwidth,
                Gain = source[i].Gain
            };
        }

        return bands;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopInternal();
    }
}
