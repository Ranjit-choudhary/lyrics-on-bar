using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using NAudio.Wave;
using TaskbarLyrics.Core.Utilities;
using Whisper.net;
using Whisper.net.Ggml;

namespace LyricsOnBar;

/// <summary>
/// Last-resort lyrics: listens to what the PC is playing (WASAPI loopback) and writes down the sung words with a
/// small on-device Whisper model. Opt-in, only runs while a song has no lyrics, and stops as soon as it isn't needed.
/// Text lags the music by a few seconds, because each chunk is transcribed after it has been heard.
/// </summary>
public sealed partial class VocalRecognizer : IDisposable
{
    private const int SampleRate = 16_000;
    private static readonly TimeSpan ChunkLength = TimeSpan.FromSeconds(7);

    public static string ModelPath => SpeechModel.Path;

    private readonly object _gate = new();
    private readonly List<float> _buffer = new(SampleRate * 8);
    private WasapiLoopbackCapture? _capture;
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private string _lastText = string.Empty;

    /// <summary>Raised (on a worker thread) with each newly recognised line, already in English letters when possible.</summary>
    public event Action<string>? Heard;

    public bool IsRunning => _capture is not null || _starting;

    private volatile bool _starting;

    /// <summary>Downloads the ~57 MB speech model once (from the whisper.cpp model repository on Hugging Face).</summary>
    public static async Task DownloadModelAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        var temp = ModelPath + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        await using (var source = await new WhisperGgmlDownloader(http).GetGgmlModelAsync(GgmlType.Base, QuantizationType.Q5_1, cancellationToken))
        await using (var target = File.Create(temp))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                progress?.Report(total / 57_000_000.0);
            }
        }

        File.Move(temp, ModelPath, overwrite: true);
    }

    /// <summary>Loads the model and starts listening on a worker thread, so the UI never waits on the 57 MB load.</summary>
    public void Start()
    {
        if (IsRunning || !SpeechModel.IsReady) return;
        _starting = true;
        Task.Run(StartCore);
    }

    private void StartCore()
    {
        try
        {
            try { _worker?.Wait(1500); } catch { } // the previous run must release the model first
            _factory ??= WhisperFactory.FromPath(ModelPath);
            _processor ??= _factory.CreateBuilder()
                .WithLanguage("auto")
                .WithThreads(Math.Clamp(Environment.ProcessorCount / 3, 2, 4))
                .WithNoContext()
                .Build();
            lock (_gate) _buffer.Clear();
            _capture = new WasapiLoopbackCapture();
            _capture.DataAvailable += OnData;
            _cts = new CancellationTokenSource();
            _worker = Task.Run(() => RunAsync(_cts.Token));
            _capture.StartRecording();
        }
        catch (Exception exception)
        {
            Log.Warn($"Vocal recognition could not start: {exception.Message}");
            Stop();
        }
        finally
        {
            _starting = false;
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        if (_capture is { } capture)
        {
            capture.DataAvailable -= OnData;
            try { capture.StopRecording(); } catch { }
            capture.Dispose();
        }

        _capture = null;
        _lastText = string.Empty;
        lock (_gate) _buffer.Clear();
    }

    /// <summary>Downmixes the loopback stream to mono and resamples it to 16 kHz for the model.</summary>
    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (_capture?.WaveFormat is not { } format || e.BytesRecorded == 0) return;
        if (format.Encoding != WaveFormatEncoding.IeeeFloat && format.Encoding != WaveFormatEncoding.Extensible) return;
        var channels = format.Channels;
        var frames = e.BytesRecorded / 4 / channels;
        var step = format.SampleRate / (double)SampleRate;
        lock (_gate)
        {
            var next = _phase;
            while (next < frames)
            {
                var i = (int)next;
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += BitConverter.ToSingle(e.Buffer, (i * channels + c) * 4);
                _buffer.Add(sum / channels);
                next += step;
            }

            _phase = next - frames;
            if (_buffer.Count > SampleRate * 30) _buffer.RemoveRange(0, _buffer.Count - SampleRate * 30);
        }
    }

    private double _phase;

    private async Task RunAsync(CancellationToken token)
    {
        var chunkSamples = (int)(SampleRate * ChunkLength.TotalSeconds);
        while (!token.IsCancellationRequested)
        {
            float[]? chunk = null;
            lock (_gate)
            {
                if (_buffer.Count >= chunkSamples)
                {
                    chunk = _buffer.GetRange(0, chunkSamples).ToArray();
                    _buffer.RemoveRange(0, chunkSamples);
                }
            }

            if (chunk is null)
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                continue;
            }

            // Silence (or a paused player) needs no work.
            if (Rms(chunk) < 0.01) continue;
            try
            {
                var parts = new List<string>();
                await foreach (var segment in _processor!.ProcessAsync(chunk, token).ConfigureAwait(false))
                {
                    var text = Clean(segment.Text);
                    if (text.Length > 0 && segment.Probability > 0.35f) parts.Add(text);
                }

                var line = string.Join(" ", parts).Trim();
                if (line.Length == 0 || line == _lastText) continue;
                _lastText = line;
                if (LocalTransliterator.TryTransliterate(line, out var latin)) line = latin;
                Heard?.Invoke(line);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                Log.Warn($"Vocal recognition failed on a chunk: {exception.Message}");
            }
        }
    }

    private static double Rms(float[] samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>Drops the model's non-lyric outputs ("[Music]", "♪", "Thanks for watching!").</summary>
    internal static string Clean(string text)
    {
        var t = NoiseRegex().Replace(text, " ");
        t = Regex.Replace(t, @"\s+", " ").Trim(' ', '-', '.', ',');
        return HallucinationRegex().IsMatch(t) ? string.Empty : t;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^\)]*\)|[♪♫🎵🎶]+|\*[^*]*\*")]
    private static partial Regex NoiseRegex();

    [GeneratedRegex(@"^(thank(s| you)( so much)? for watching|subscribe|please subscribe|you|music|thank you\.?)$", RegexOptions.IgnoreCase)]
    private static partial Regex HallucinationRegex();

    public void Dispose()
    {
        Stop();
        try { _worker?.Wait(2000); } catch { }
        _processor?.Dispose();
        _factory?.Dispose();
        _cts?.Dispose();
    }
}

/// <summary>Where the speech model lives. Kept apart from <see cref="VocalRecognizer"/> so checking for it never loads the speech libraries.</summary>
public static class SpeechModel
{
    public static string Path { get; } = System.IO.Path.Combine(SettingsStore.Folder, "models", "ggml-base-q5_1.bin");
    public static bool IsReady => File.Exists(Path);
}
