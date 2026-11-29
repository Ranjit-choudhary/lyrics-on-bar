using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace LyricsOnBar;

/// <summary>
/// The seek bar drawn like a phone's media player: the part already played is a moving wavy line, the rest a flat
/// line, with a small upright playhead between them. While music plays the wave flows forward and swells with the
/// loudness and beats (see <see cref="AudioSpectrum"/>); on pause it smoothly flattens into a straight line.
/// Runs at 30 fps only while <see cref="Running"/>, and stops completely once flat.
/// </summary>
internal sealed class SoundWave : FrameworkElement
{
    private const double Wavelength = 22;
    private const double CalmAmplitude = 2.4;   // px, gentle wave for quiet music
    private const double ExtraAmplitude = 3.2;  // px added for loud parts and beats

    private readonly float[] _levels = new float[AudioSpectrum.Bands];
    private readonly DispatcherTimer _frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private DateTime _lastStep = DateTime.UtcNow;
    private double _amplitude;
    private double _phase;
    private double _slowLoudness;
    private bool _running;
    private bool _listening;
    private bool _hot;

    public SoundWave()
    {
        IsHitTestVisible = false;
        if (!PlayerCard.AnimationsEnabled) _amplitude = CalmAmplitude + 1.2; // snapshots: a frozen moment mid-song
        _frame.Tick += (_, _) => Step();
    }

    public Color Played { get; set; } = Color.FromRgb(0x9D, 0x7B, 0xFA);
    public Color Unplayed { get; set; } = Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF);

    /// <summary>Where the playhead is drawn. Reads the (gliding) fill width when given, so the wave follows it smoothly.</summary>
    public FrameworkElement? FillSource { get; set; }

    private double _fraction;
    public double Fraction
    {
        get => _fraction;
        set { if (Math.Abs(value - _fraction) > 0.0005) { _fraction = value; InvalidateVisual(); } }
    }

    /// <summary>Pointer over the seek bar: thicker lines.</summary>
    public bool Hot
    {
        get => _hot;
        set { if (value != _hot) { _hot = value; InvalidateVisual(); } }
    }

    public bool Running
    {
        get => _running;
        set
        {
            if (value == _running) return;
            _running = value;
            if (value && !_listening) { AudioSpectrum.AddUser(); _listening = true; }
            if (!value && _listening) { AudioSpectrum.RemoveUser(); _listening = false; }
            _lastStep = DateTime.UtcNow;
            _frame.Start(); // when stopping, keeps going until the wave has flattened
        }
    }

    private void Step()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastStep).TotalSeconds, 0, 0.1);
        _lastStep = now;

        double goal = 0, loud = 0;
        if (_running)
        {
            AudioSpectrum.Read(_levels);
            if (AudioSpectrum.Available)
            {
                foreach (var level in _levels) loud += level;
                loud /= _levels.Length;
                _slowLoudness += (loud - _slowLoudness) * 0.06;
                var punch = Math.Max(0, loud - _slowLoudness) * 4;
                goal = loud < 0.02 ? CalmAmplitude * 0.5 : CalmAmplitude + ExtraAmplitude * Math.Clamp(loud * 0.8 + punch, 0, 1);
            }
            else
            {
                goal = CalmAmplitude + 0.6; // no audio reading: a steady wave, like a phone
                loud = 0.4;
            }
        }

        var before = _amplitude;
        // Swell quickly on a beat, settle gently; flatten smoothly on pause.
        _amplitude += (goal - _amplitude) * (goal > _amplitude ? 0.4 : 0.1);
        if (_running || _amplitude > 0.05)
        {
            // About one wavelength per second, a little faster when the music is loud.
            _phase += dt * 2 * Math.PI * (0.9 + 0.8 * loud);
        }

        if (!_running && _amplitude < 0.05)
        {
            _amplitude = 0;
            _frame.Stop();
        }

        if (Math.Abs(_amplitude - before) > 0.001 || _running) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var mid = height / 2;
        var head = FillSource is { IsLoaded: true } fill ? fill.ActualWidth : _fraction * width;
        head = Math.Clamp(head, 0, width);
        var thick = _hot ? 4.0 : 3.0;
        const double gap = 4;

        // Played part: the wave, easing in from the left edge and flattening into the playhead.
        if (head > 1)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var end = Math.Max(0, head - gap);
                var steps = Math.Max(2, (int)(end / 1.5));
                for (var i = 0; i <= steps; i++)
                {
                    var x = end * i / steps;
                    var taper = Math.Min(1, Math.Min(x, end - x) / (Wavelength / 2));
                    var y = mid + _amplitude * taper * Math.Sin(2 * Math.PI * x / Wavelength - _phase);
                    if (i == 0) g.BeginFigure(new Point(x, y), false, false);
                    else g.LineTo(new Point(x, y), true, true);
                }
            }

            geometry.Freeze();
            dc.DrawGeometry(null, Pen(Played, thick), geometry);
        }

        // Still to play: a flat, dim line.
        if (head + gap < width - 1)
            dc.DrawLine(Pen(Unplayed, thick), new Point(head + gap, mid), new Point(width - thick / 2, mid));

        // Playhead: a small upright pill.
        var pill = new Rect(head - 2, mid - 7, 4, 14);
        dc.DrawRoundedRectangle(new SolidColorBrush(Played), null, pill, 2, 2);
    }

    private static Pen Pen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }
}
