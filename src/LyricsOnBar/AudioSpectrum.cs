using NAudio.Dsp;
using NAudio.Wave;
using TaskbarLyrics.Core.Utilities;

namespace LyricsOnBar;

/// <summary>
/// Live loudness per frequency band of whatever the PC is playing, for the sound-wave bars in the player.
/// Listens to the speaker output (WASAPI loopback) only while a player is open and music plays; nothing is stored
/// or sent anywhere. If the audio device can't be opened, <see cref="Available"/> stays false and the bars fall back
/// to a gentle made-up motion.
/// </summary>
internal static class AudioSpectrum
{
    public const int Bands = 36;
    private const int FftLog = 10; // 1024 samples ≈ 21 ms at 48 kHz
    private const int FftSize = 1 << FftLog;

    private static readonly object Gate = new();
    private static readonly float[] Levels = new float[Bands];
    private static readonly float[] Window = Enumerable.Range(0, FftSize)
        .Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1)))).ToArray();
    private static readonly float[] Samples = new float[FftSize];
    private static readonly Complex[] Fft = new Complex[FftSize];
    private static int[] _bandEdges = [];
    private static int _filled;
    private static float _peakDb = -40;
    private static WasapiLoopbackCapture? _capture;
    private static int _users;
    private static DateTime _lastSound;

    /// <summary>True while the speaker output is being read and something audible came through recently.</summary>
    public static bool Available { get; private set; }

    public static void AddUser()
    {
        if (++_users == 1) Start();
    }

    public static void RemoveUser()
    {
        if (_users == 0) return;
        if (--_users == 0) Stop();
    }

    /// <summary>Copies the latest band levels (0–1, low to high frequencies) into <paramref name="target"/>.</summary>
    public static void Read(float[] target)
    {
        lock (Gate) Array.Copy(Levels, target, Math.Min(target.Length, Bands));
        Available = _capture is not null && DateTime.UtcNow - _lastSound < TimeSpan.FromSeconds(1.5);
    }

    private static void Start()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            var format = capture.WaveFormat;
            if (format.Encoding != WaveFormatEncoding.IeeeFloat && format.BitsPerSample != 32)
            {
                capture.Dispose();
                return;
            }

            _bandEdges = BandEdges(format.SampleRate);
            _filled = 0;
            capture.DataAvailable += (_, e) => OnData(e.Buffer, e.BytesRecorded, format.Channels);
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null) Log.Warn($"Sound waves stopped: {e.Exception.Message}");
                if (ReferenceEquals(_capture, capture)) { _capture = null; capture.Dispose(); }
            };
            capture.StartRecording();
            _capture = capture;
        }
        catch (Exception ex)
        {
            Log.Warn($"Sound waves unavailable: {ex.Message}");
            _capture = null;
        }
    }

    private static void Stop()
    {
        var capture = _capture;
        _capture = null;
        Available = false;
        lock (Gate) Array.Clear(Levels);
        if (capture is null) return;
        try { capture.StopRecording(); capture.Dispose(); } catch { }
    }

    /// <summary>Log-spaced FFT bin edges from about 50 Hz to 14 kHz, so bass and treble get a fair share of bars.</summary>
    private static int[] BandEdges(int sampleRate)
    {
        var edges = new int[Bands + 1];
        double low = 50, high = Math.Min(14000, sampleRate / 2.0 - 1);
        for (var i = 0; i <= Bands; i++)
        {
            var hz = low * Math.Pow(high / low, i / (double)Bands);
            edges[i] = Math.Clamp((int)Math.Round(hz * FftSize / sampleRate), 1, FftSize / 2 - 1);
        }

        for (var i = 1; i <= Bands; i++) edges[i] = Math.Max(edges[i], edges[i - 1] + 1); // every band gets a bin
        return edges;
    }

    private static void OnData(byte[] buffer, int bytes, int channels)
    {
        var frames = bytes / (4 * channels);
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++) sum += BitConverter.ToSingle(buffer, (f * channels + c) * 4);
            Samples[_filled++] = sum / channels;
            if (_filled == FftSize)
            {
                Analyse();
                _filled = 0;
            }
        }
    }

    private static void Analyse()
    {
        for (var i = 0; i < FftSize; i++) Fft[i] = new Complex { X = Samples[i] * Window[i], Y = 0 };
        FastFourierTransform.FFT(true, FftLog, Fft);

        Span<float> db = stackalloc float[Bands];
        var loudest = -120f;
        for (var b = 0; b < Bands; b++)
        {
            float energy = 0;
            for (var k = _bandEdges[b]; k < Math.Min(_bandEdges[b + 1], _bandEdges[^1] + 1); k++)
                energy = Math.Max(energy, Fft[k].X * Fft[k].X + Fft[k].Y * Fft[k].Y);
            // Treble is naturally quieter; tilt it up a little so the right side of the wave moves too.
            db[b] = 10 * MathF.Log10(energy + 1e-12f) + 9f * b / Bands;
            loudest = Math.Max(loudest, db[b]);
        }

        // Auto-gain: follow the loud parts quickly, relax slowly, so quiet and loud songs both fill the bars.
        _peakDb = loudest > _peakDb ? loudest : Math.Max(loudest, _peakDb - 0.15f);
        var silent = loudest < -95;
        if (!silent) _lastSound = DateTime.UtcNow;
        const float range = 42;
        lock (Gate)
        {
            for (var b = 0; b < Bands; b++)
                Levels[b] = silent ? 0 : Math.Clamp((db[b] - (_peakDb - range)) / range, 0, 1);
        }
    }
}
