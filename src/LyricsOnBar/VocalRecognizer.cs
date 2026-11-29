using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using NAudio.Wave;
using TaskbarLyrics.Core.Utilities;
using Whisper.net;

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

    /// <summary>Diagnostics: (audio level, recognised text or null when skipped as silent) for each chunk.</summary>
    public event Action<double, string?>? ChunkChecked;

    /// <summary>Diagnostics: every segment the model returns, before filtering (self-test only).</summary>
    public event Action<string>? RawSegment;

    public bool IsRunning => _capture is not null || _starting;

    private volatile bool _starting;

    /// <summary>Official whisper.cpp model repository (redirects to Hugging Face's CDN).</summary>
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin";
    private const long ExpectedModelBytes = 59_707_625;
    // SHA-256 that Hugging Face publishes for this file; a damaged or swapped download is thrown away.
    private const string ExpectedModelSha256 = "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898";

    /// <summary>Downloads the ~57 MB speech model once, with one retry, and checks it arrived whole.</summary>
    public static async Task DownloadModelAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        var temp = ModelPath + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsOnBar/1.2");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                var reported = response.Content.Headers.ContentLength;
                var length = reported ?? ExpectedModelBytes;
                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var target = File.Create(temp))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        total += read;
                        if (total > ExpectedModelBytes) throw new IOException("The download is larger than the speech model should be.");
                        progress?.Report(total / (double)length);
                    }

                    if (reported is { } size && total < size) throw new IOException($"Download stopped early ({total:N0} of {size:N0} bytes).");
                }

                await using (var check = File.OpenRead(temp))
                {
                    var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(check, cancellationToken));
                    if (!hash.Equals(ExpectedModelSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        check.Close();
                        File.Delete(temp);
                        throw new IOException("The downloaded speech model didn't match the published file, so it was deleted.");
                    }
                }

                File.Move(temp, ModelPath, overwrite: true);
                return;
            }
            catch (Exception) when (attempt < 2 && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(1500, cancellationToken);
            }
        }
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
            EnsureProcessor();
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
            var level = Rms(chunk);
            if (level < 0.01)
            {
                ChunkChecked?.Invoke(level, null);
                continue;
            }

            try
            {
                var parts = new List<string>();
                await foreach (var segment in _processor!.ProcessAsync(chunk, token).ConfigureAwait(false))
                {
                    var text = Clean(segment.Text);
                    if (text.Length > 0) parts.Add(text); // Whisper.net reports Probability as 0 here; Clean() drops noise
                }

                var line = string.Join(" ", parts).Trim();
                ChunkChecked?.Invoke(level, line);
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

    /// <summary>
    /// Whisper normally pads every clip to a 30 s window (1500 audio-context frames). Our chunks are 7 s, so a
    /// 384-frame context (~7.7 s) gives the same words for about a quarter of the work, which keeps the PC cool.
    /// </summary>
    private void EnsureProcessor()
    {
        _factory ??= WhisperFactory.FromPath(ModelPath);
        _processor ??= _factory.CreateBuilder()
            .WithLanguage("auto")
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 3, 2, 4))
            .WithAudioContextSize(384)
            .WithNoContext()
            .Build();
    }

    /// <summary>Transcribes 16 kHz mono samples directly (used by the self-test; same filters as live listening).</summary>
    public async Task<string> TranscribeAsync(float[] samples, CancellationToken token)
    {
        EnsureProcessor();
        var parts = new List<string>();
        await foreach (var segment in _processor.ProcessAsync(samples, token).ConfigureAwait(false))
        {
            RawSegment?.Invoke($"raw '{segment.Text}' p={segment.Probability:0.00} lang={segment.Language}");
            var text = Clean(segment.Text);
            if (text.Length > 0) parts.Add(text); // Whisper.net reports Probability as 0 here; Clean() drops noise
        }

        return string.Join(" ", parts).Trim();
    }

    private static double Rms(float[] samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>Drops the model's non-lyric outputs ("[Music]", "â™ª", "Thanks for watching!").</summary>
    internal static string Clean(string text)
    {
        var t = NoiseRegex().Replace(text, " ");
        t = Regex.Replace(t, @"\s+", " ").Trim(' ', '-', '.', ',');
        return HallucinationRegex().IsMatch(t) ? string.Empty : t;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^\)]*\)|[â™ªâ™«ðŸŽµðŸŽ¶]+|\*[^*]*\*")]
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
