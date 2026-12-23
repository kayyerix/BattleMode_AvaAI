using System;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace BattleMode.Views;

internal enum Mood { Idle, Listening, Thinking, Speaking, Asleep, Happy, Excited, Surprised, Curious, Confused, Serious, Annoyed, Sad, Proud, Sleepy, Offline, Love, Laughing, Determined, Shy, Bored, Wink, Ready }

/// <summary>Wajah Ava: dua mata. Bentuk, kemiringan, dan warna mengikuti emosi.</summary>
internal sealed class AvaEyes : Viewbox
{
    private readonly Path[] _eye = new Path[2];
    private readonly ScaleTransform[] _open = { new(1, 1), new(1, 1) };
    private readonly RotateTransform[] _tilt = { new(), new() };
    private readonly ScaleTransform _blink = new(1, 1);
    private readonly TranslateTransform _move = new();
    private readonly SolidColorBrush _color = new();
    private readonly DispatcherTimer _rest = new();
    private Mood _now;

    /// <summary>Emosi jawaban terakhir; dipakai selagi Ava bicara.</summary>
    public Mood Emotion { get; set; } = Mood.Idle;

    public AvaEyes(double height)
    {
        Height = height;
        var face = new Canvas { Width = 120, Height = 48 };
        for (int i = 0; i < 2; i++)
        {
            var group = new TransformGroup();
            foreach (Transform t in new Transform[] { _blink, _open[i], _tilt[i], _move }) group.Children.Add(t);
            _eye[i] = new Path { Width = 40, Height = 28, Fill = _color, RenderTransform = group, RenderTransformOrigin = new Point(.5, .5) };
            Canvas.SetLeft(_eye[i], 14 + i * 52); Canvas.SetTop(_eye[i], 10);
            face.Children.Add(_eye[i]);
        }
        Child = face;
        // Emosi mereda ke tenang, lalu mengantuk kalau lama didiamkan.
        _rest.Tick += (_, _) => { _rest.Stop(); Set(_now == Mood.Idle ? Mood.Sleepy : Mood.Idle); };
        Loaded += (_, _) => Blink();
        Set(Mood.Idle);
    }

    /// <summary>Memisahkan tag emosi "[happy] ..." dari jawaban.</summary>
    public static (Mood Mood, string Text) Parse(string answer)
    {
        var m = Regex.Match(answer, @"^\s*\[(\w+)\]\s*");
        return m.Success && Enum.TryParse(m.Groups[1].Value, true, out Mood mood)
            ? (mood, answer[m.Length..]) : (Mood.Idle, answer);
    }

    private static (string, double, double, double, string) Look(Mood mood) => mood switch
    {
        Mood.Happy => ("M0,22 C4,2 36,2 40,22 L33,22 C30,11 10,11 7,22 Z", 1, 1, 0, "#5EE6D0"),
        Mood.Excited => ("M20,0 C28,0 34,6 34,14 C34,22 28,28 20,28 C12,28 6,22 6,14 C6,6 12,0 20,0 Z", 1.2, 1.2, 0, "#8FF2E2"),
        Mood.Surprised => ("M20,0 C28,0 34,6 34,14 C34,22 28,28 20,28 C12,28 6,22 6,14 C6,6 12,0 20,0 Z", 1.45, 1.45, 0, "#C9FFF5"),
        Mood.Curious => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 1.3, 0.8, 0, "#8FF2E2"),
        Mood.Confused => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.55, 1.2, 7, "#8FF2E2"),
        Mood.Serious => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.7, 0.7, 14, "#5EE6D0"),
        Mood.Annoyed => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.45, 0.45, 10, "#FFB454"),
        Mood.Sad => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.8, 0.8, -16, "#6FB8FF"),
        Mood.Proud => ("M0,22 C4,2 36,2 40,22 L33,22 C30,11 10,11 7,22 Z", 0.6, 0.6, 0, "#C9FFF5"),
        Mood.Sleepy => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.25, 0.25, -4, "#5EE6D0"),
        Mood.Offline => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 0.55, 0.55, -8, "#FFB454"),
        Mood.Listening => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 1.35, 1.35, 0, "#8FF2E2"),
        Mood.Thinking => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", .6, .6, 0, "#5EE6D0"),
        Mood.Asleep => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", .08, .08, 0, "#5EE6D0"),
        Mood.Love => ("M20,28 C2,17 2,2 12,1 C17,1 20,5 20,8 C20,5 23,1 28,1 C38,2 38,17 20,28 Z", 1.1, 1.1, 0, "#FF8FB1"),
        Mood.Laughing => ("M0,22 C4,2 36,2 40,22 L33,22 C30,11 10,11 7,22 Z", 1.2, 1.2, 8, "#8FF2E2"),
        Mood.Determined => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", .75, .75, 20, "#C9FFF5"),
        Mood.Shy => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", .5, .5, -10, "#FF8FB1"),
        Mood.Bored => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", .35, .35, 0, "#8FA9AD"),
        Mood.Wink => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 1, .1, 0, "#8FF2E2"),
        // mata menajam dengan kilau bintang: siap tempur
        Mood.Ready => ("M1,8 C10,0 30,0 39,8 C39,21 31,28 20,28 C9,28 1,21 1,8 Z M20,6 L22.6,12.4 L29,15 L22.6,17.6 L20,24 L17.4,17.6 L11,15 L17.4,12.4 Z", 1.2, 1.2, 13, "#C9FFF5"),
        _ => ("M0,0 H40 V8 C40,22 32,28 20,28 C8,28 0,22 0,8 Z", 1, 1, 0, "#5EE6D0")
    };

    public void Set(Mood mood)
    {
        _now = mood;
        var (shape, left, right, tilt, color) = Look(mood == Mood.Speaking ? Emotion : mood);
        var data = Geometry.Parse(shape);
        _color.Color = (Color)ColorConverter.ConvertFromString(color);
        double[] open = { left, right };
        for (int i = 0; i < 2; i++)
        {
            _eye[i].Data = data;
            _tilt[i].BeginAnimation(RotateTransform.AngleProperty, Ease(i == 0 ? tilt : -tilt));
            _open[i].BeginAnimation(ScaleTransform.ScaleYProperty,
                mood == Mood.Speaking ? Loop(open[i], open[i] * .72, .22) : mood == Mood.Ready ? Snap(open[i]) : Ease(open[i]));
        }
        Child.Effect = mood == Mood.Ready
            ? new System.Windows.Media.Effects.DropShadowEffect { Color = _color.Color, BlurRadius = 14, ShadowDepth = 0 } : null;
        _move.BeginAnimation(TranslateTransform.XProperty, mood == Mood.Thinking ? Loop(-7, 7, .8) : null);
        _move.BeginAnimation(TranslateTransform.YProperty, mood is Mood.Excited or Mood.Happy or Mood.Laughing or Mood.Love ? Loop(0, -5, .28) : null);
        _rest.Stop();
        if (mood is Mood.Listening or Mood.Thinking or Mood.Speaking or Mood.Asleep or Mood.Sleepy) return;
        _rest.Interval = TimeSpan.FromSeconds(mood == Mood.Idle ? 120 : 6);
        _rest.Start();
    }

    private static DoubleAnimation Ease(double to) => new(to, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase() };

    /// <summary>Memejam sekejap lalu membuka dengan pantulan.</summary>
    private static DoubleAnimation Snap(double to) => new(.08, to, TimeSpan.FromMilliseconds(420))
        { EasingFunction = new BackEase { Amplitude = .7, EasingMode = EasingMode.EaseOut } };

    private void Blink()
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(4.5), RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (v, t) in new[] { (1.0, 0.0), (1.0, 4.2), (.08, 4.3), (1.0, 4.42) })
            a.KeyFrames.Add(new LinearDoubleKeyFrame(v, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t))));
        Timeline.SetDesiredFrameRate(a, 30);
        _blink.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    private static DoubleAnimation Loop(double from, double to, double seconds)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 30);
        return a;
    }
}
