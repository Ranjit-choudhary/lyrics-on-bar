using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace LyricsOnBar;

/// <summary>
/// Row of thin bars above the seek bar that rise and fall with the music (see <see cref="AudioSpectrum"/>).
/// Bars left of the playhead use the accent colour, the rest are dim, so the wave doubles as progress.
/// Runs at 30 fps only while <see cref="Running"/>; when stopped it settles into a low still wave.
/// </summary>
internal sealed class SoundWave : FrameworkElement
{
    private const int Count = AudioSpectrum.Bands;
    private readonly float[] _target = new float[Count];
    private readonly float[] _shown = new float[Count];
    private readonly DispatcherTimer _frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DateTime _born = DateTime.UtcNow;
    private bool _running;
    private bool _listening;

    public SoundWave()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        // Resting shape: a soft hill, so the row looks intentional even when paused.
        for (var i = 0; i < Count; i++) _shown[i] = Resting(i);
        if (!PlayerCard.AnimationsEnabled)
        {
            // Snapshots: a frozen frame of a song in full swing.
            for (var i = 0; i < Count; i++)
                _shown[i] = (float)Math.Clamp(0.45 + 0.3 * Math.Sin(i * 0.9) * Math.Cos(i * 0.37) + 0.2 * Math.Sin(i * 2.3) - i * 0.006, 0.12, 0.95);
        }
        _frame.Tick += (_, _) => Step();
    }

    public Brush Played { get; set; } = Brushes.MediumPurple;
    public Brush Unplayed { get; set; } = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

    private double _fraction;
    public double Fraction
    {
        get => _fraction;
        set { if (Math.Abs(value - _fraction) > 0.001) { _fraction = value; InvalidateVisual(); } }
    }

    /// <summary>Called every frame with the overall low / mid / high loudness, for the little equalizer by the title.</summary>
    public event Action<double, double, double>? Levels;

    public bool Running
    {
        get => _running;
        set
        {
            if (value == _running) return;
            _running = value;
            if (value)
            {
                if (!_listening) { AudioSpectrum.AddUser(); _listening = true; }
                _frame.Start();
            }
            else
            {
                if (_listening) { AudioSpectrum.RemoveUser(); _listening = false; }
                // Keep stepping until the bars have eased back down, then stop.
                _frame.Start();
            }
        }
    }

    private static float Resting(int i) => 0.10f + 0.10f * MathF.Sin(MathF.PI * (i + 0.5f) / Count);

    private void Step()
    {
        if (_running)
        {
            AudioSpectrum.Read(_target);
            if (!AudioSpectrum.Available)
            {
                // No audio reading (device busy, or the music app is muted): a calm made-up wave instead.
                var t = (DateTime.UtcNow - _born).TotalSeconds;
                for (var i = 0; i < Count; i++)
                    _target[i] = (float)(0.28 + 0.22 * Math.Sin(t * 3.1 + i * 0.55) * Math.Sin(t * 1.7 + i * 0.23));
            }
        }
        else
        {
            for (var i = 0; i < Count; i++) _target[i] = Resting(i);
        }

        var moving = false;
        for (var i = 0; i < Count; i++)
        {
            // Jump up quickly, fall back gently: reads as a beat rather than flicker.
            var goal = Math.Max(_target[i], 0.06f);
            var rate = goal > _shown[i] ? 0.6f : 0.18f;
            var next = _shown[i] + (goal - _shown[i]) * rate;
            if (Math.Abs(next - _shown[i]) > 0.002f) moving = true;
            _shown[i] = next;
        }

        if (!_running && !moving) _frame.Stop();
        InvalidateVisual();

        if (Levels is { } levels)
        {
            float Avg(int from, int to) { float s = 0; for (var i = from; i < to; i++) s += _shown[i]; return s / (to - from); }
            levels(Avg(0, Count / 4), Avg(Count / 4, Count * 3 / 4), Avg(Count * 3 / 4, Count));
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 28);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var slot = width / Count;
        var bar = Math.Max(1.5, slot * 0.6);
        var playhead = _fraction * width;
        for (var i = 0; i < Count; i++)
        {
            var h = Math.Max(2, _shown[i] * height);
            var x = i * slot + (slot - bar) / 2;
            var brush = x + bar / 2 <= playhead ? Played : Unplayed;
            dc.DrawRoundedRectangle(brush, null, new Rect(x, height - h, bar, h), bar / 2, bar / 2);
        }
    }
}
