using System.Diagnostics;
using System.IO;

namespace LyricsOnBar;

/// <summary>Headless check of the listening fallback: model download, loopback capture, transcription.</summary>
internal static class ListenTest
{
    public static async Task RunAsync(int seconds, string logPath)
    {
        await using var log = new StreamWriter(logPath, append: false) { AutoFlush = true };
        var clock = Stopwatch.StartNew();
        void Write(string text) => log.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}s] {text}");
        try
        {
            if (!SpeechModel.IsReady)
            {
                Write("downloading model…");
                var last = -1;
                await VocalRecognizer.DownloadModelAsync(new Progress<double>(p =>
                {
                    var pct = (int)(p * 100) / 10 * 10;
                    if (pct != last) { last = pct; Write($"download {pct}%"); }
                }), CancellationToken.None);
                Write($"model ready: {new FileInfo(SpeechModel.Path).Length / 1e6:0.0} MB");
            }

            using var recognizer = new VocalRecognizer();
            recognizer.RawSegment += Write;

            // 1) Offline check: Windows' own voice speaks a sentence into memory (nothing is played aloud).
            using (var synth = new Windows.Media.SpeechSynthesis.SpeechSynthesizer())
            {
                const string sentence = "I can see the city lights tonight, and I will sing until the morning comes.";
                using var spoken = await synth.SynthesizeTextToStreamAsync(sentence);
                using var managed = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(spoken);
                using var copy = new MemoryStream();
                await managed.CopyToAsync(copy);
                var samples = Wav16kMono(copy.ToArray());
                var watch = Stopwatch.StartNew();
                var heard = await recognizer.TranscribeAsync(samples, CancellationToken.None);
                Write($"self-test said: '{sentence}'");
                Write($"self-test heard: '{heard}'  ({samples.Length / 16000.0:0.0}s of audio in {watch.ElapsedMilliseconds} ms, incl. model load)");
                watch.Restart();
                await recognizer.TranscribeAsync(samples, CancellationToken.None);
                Write($"second pass (model already loaded): {watch.ElapsedMilliseconds} ms");

                Write("voices: " + string.Join(", ", Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.Select(v => $"{v.DisplayName} ({v.Language})")));
                var hindi = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("hi", StringComparison.OrdinalIgnoreCase));
                if (hindi is not null)
                {
                    synth.Voice = hindi;
                    const string hindiSentence = "तुम ही हो, अब तुम ही हो, ज़िंदगी अब तुम ही हो";
                    using var hs = await synth.SynthesizeTextToStreamAsync(hindiSentence);
                    using var hm = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(hs);
                    using var hc = new MemoryStream();
                    await hm.CopyToAsync(hc);
                    var hindiHeard = await recognizer.TranscribeAsync(Wav16kMono(hc.ToArray()), CancellationToken.None);
                    var shown = TaskbarLyrics.Core.Utilities.LocalTransliterator.TryTransliterate(hindiHeard, out var latin) ? latin : hindiHeard;
                    Write($"hindi said: '{hindiSentence}'");
                    Write($"hindi heard: '{hindiHeard}'  → on the bar: '{shown}'");
                }
            }
            recognizer.Heard += text => Write($"HEARD: {text}");
            recognizer.ChunkChecked += (level, text) =>
                Write($"chunk level={level:0.000} {(text is null ? "(silent, skipped)" : $"text='{text}'")}");
            var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            foreach (var session in manager.GetSessions())
                Write($"session {session.SourceAppUserModelId}: {session.GetPlaybackInfo().PlaybackStatus}");
            var process = Process.GetCurrentProcess();
            var cpuStart = process.TotalProcessorTime;
            recognizer.Start();
            Write("listening…");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            process.Refresh();
            var cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / seconds / Environment.ProcessorCount * 100;
            Write($"running={recognizer.IsRunning} cpu={cpu:0.0}% private={process.PrivateMemorySize64 / 1e6:0} MB");
            recognizer.Stop();
            Write("stopped");
        }
        catch (Exception exception)
        {
            Write("ERROR: " + exception);
        }
    }

    /// <summary>Reads a 16-bit PCM WAV and converts it to 16 kHz mono floats.</summary>
    private static float[] Wav16kMono(byte[] wav)
    {
        var channels = BitConverter.ToInt16(wav, 22);
        var rate = BitConverter.ToInt32(wav, 24);
        var bits = BitConverter.ToInt16(wav, 34);
        var offset = 12;
        while (offset + 8 <= wav.Length && System.Text.Encoding.ASCII.GetString(wav, offset, 4) != "data")
            offset += 8 + BitConverter.ToInt32(wav, offset + 4);
        var start = offset + 8;
        if (bits != 16) throw new InvalidDataException($"Expected 16-bit PCM, got {bits}-bit.");
        var frames = (wav.Length - start) / 2 / channels;
        var step = rate / 16000.0;
        var output = new List<float>((int)(frames / step) + 1);
        for (var t = 0.0; t < frames; t += step)
        {
            var i = (int)t;
            float sum = 0;
            for (var c = 0; c < channels; c++) sum += BitConverter.ToInt16(wav, start + (i * channels + c) * 2) / 32768f;
            output.Add(sum / channels);
        }

        return [.. output];
    }
}
