using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace LyricsOnBar;

/// <summary>
/// Flowing wave lines above the seek bar that swell and move with the music (see <see cref="AudioSpectrum"/>).
/// Three soft lines drift at different speeds; their height follows the loudness, jumps on beats, and their shape
/// follows the bass (left) to treble (right). The part before the playhead uses the accent colour, so the waves
/// double as progress. Runs at 30 fps only while <see cref="Running"/>; when stopped it calms to a gentle ripple.
/// </summary>
internal sealed class SoundWave : FrameworkElement
{
    private const int Bands = AudioSpectrum.Bands;
    private const int Points = 72;
    private static readonly (double Cycles, double Speed, double Size, double Opacity, double Thickness)[] Layers =
    [
        (1.5, 2.2, 1.00, 1.00, 2.0),
        (2.3, -2.9, 0.72, 0.55, 1.6),
        (3.4, 3.7, 0.48, 0.32, 1.3)
    ];

    private readonly float[] _target = new float[Bands];
    private readonly float[] _shape = new float[Bands];
    private readonly double[] _phase = new double[Layers.Length];
    private readonly DispatcherTimer _frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private DateTime _lastStep = DateTime.UtcNow;
    private readonly DateTime _born = DateTime.UtcNow;
    private double _amplitude = Calm;
    private double _slowLoudness;
    private bool _running;
    private bool _listening;
    private const double Calm = 0.12;

    public SoundWave()
    {
        IsHitTestVisible = false;
        for (var i = 0; i < Bands; i++) _shape[i] = 0.5f;
        for (var k = 0; k < Layers.Length; k++) _phase[k] = k * 1.7;
        if (!PlayerCard.AnimationsEnabled)
        {
            // Snapshots: a frozen moment of a song in full swing.
            _amplitude = 0.85;
            for (var i = 0; i < Bands; i++) _shape[i] = (float)(0.75 - 0.35 * i / Bands);
        }

        _frame.Tick += (_, _) => Step();
    }

    public Color Played { get; set; } = Color.FromRgb(0x9D, 0x7B, 0xFA);
    public Color Unplayed { get; set; } = Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF);

    private double _fraction;
    public double Fraction
    {
        get => _fraction;
        set { if (Math.Abs(value - _fraction) > 0.001) { _fraction = value; InvalidateVisual(); } }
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
            _frame.Start(); // when stopping, keeps going until the waves have calmed down
        }
    }

    private void Step()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastStep).TotalSeconds, 0, 0.1);
        _lastStep = now;

        double goal;
        if (_running)
        {
            AudioSpectrum.Read(_target);
            if (!AudioSpectrum.Available)
            {
                // No audio reading (device busy, or the music app is muted): a calm made-up swell instead.
                var t = (now - _born).TotalSeconds;
                for (var i = 0; i < Bands; i++) _target[i] = 0.5f;
                goal = 0.45 + 0.15 * Math.Sin(t * 1.3);
            }
            else
            {
                double loud = 0;
                for (var i = 0; i < Bands; i++) loud += _target[i];
                loud /= Bands;
                // Beats: how far this moment is above the recent average.
                _slowLoudness += (loud - _slowLoudness) * 0.05;
                var punch = Math.Max(0, loud - _slowLoudness) * 3.5;
                goal = loud < 0.02 ? Calm : Math.Clamp(0.2 + loud * 0.7 + punch, 0, 1);
            }
        }
        else
        {
            goal = Calm;
            for (var i = 0; i < Bands; i++) _target[i] = 0.5f;
        }

        // Swell up quickly, settle gently: reads as a pulse rather than flicker.
        var before = _amplitude;
        _amplitude += (goal - _amplitude) * (goal > _amplitude ? 0.45 : 0.12);
        for (var i = 0; i < Bands; i++) _shape[i] += (_target[i] - _shape[i]) * 0.25f;

        // Lines drift faster when the music is louder; they barely move when calm.
        var pace = _running ? 0.5 + _amplitude : 0.25;
        for (var k = 0; k < Layers.Length; k++) _phase[k] += dt * Layers[k].Speed * pace;

        if (!_running && Math.Abs(_amplitude - before) < 0.001) _frame.Stop();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 28);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var mid = height / 2;
        var reach = height / 2 - 1.5;
        var split = Math.Clamp(_fraction, 0, 1);

        foreach (var (layer, k) in Layers.Select((l, k) => (l, k)))
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                for (var p = 0; p <= Points; p++)
                {
                    var u = p / (double)Points;
                    // Ends taper to the centre line; the middle swings the most.
                    var taper = Math.Pow(Math.Sin(Math.PI * u), 0.9);
                    var local = 0.45 + 0.75 * BandAt(u);
                    var y = mid + reach * _amplitude * layer.Size * taper * local *
                            Math.Sin(2 * Math.PI * layer.Cycles * u + _phase[k]);
                    var point = new Point(u * width, y);
                    if (p == 0) g.BeginFigure(point, false, false);
                    else g.LineTo(point, true, true);
                }
            }

            geometry.Freeze();
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), Opacity = layer.Opacity };
            brush.GradientStops.Add(new GradientStop(Played, 0));
            brush.GradientStops.Add(new GradientStop(Played, split));
            brush.GradientStops.Add(new GradientStop(Unplayed, split));
            brush.GradientStops.Add(new GradientStop(Unplayed, 1));
            brush.Freeze();
            var pen = new Pen(brush, layer.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
    }

    /// <summary>Smoothed band level at position <paramref name="u"/> (0 = bass on the left, 1 = treble on the right).</summary>
    private double BandAt(double u)
    {
        var x = u * (Bands - 1);
        var i = (int)x;
        if (i >= Bands - 1) return _shape[Bands - 1];
        return _shape[i] + (_shape[i + 1] - _shape[i]) * (x - i);
    }
}
