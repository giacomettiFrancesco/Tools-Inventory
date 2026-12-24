using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ToolsInventory.Setup.Wizard;

internal enum StepState
{
    None,
    Planned,
    Running,
    Done,
    Undone,

    /// <summary>Planned, but something stopped the run before.</summary>
    Skipped,
    Warning,
    Problem,
}

/// <summary>What is drawn with the brushes of the theme, and drawn again when they change.</summary>
internal abstract class Drawn : FrameworkElement
{
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(Drawn), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PaleProperty = DependencyProperty.Register(nameof(Pale), typeof(Brush), typeof(Drawn), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OnInkProperty = DependencyProperty.Register(nameof(OnInk), typeof(Brush), typeof(Drawn), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected Drawn()
    {
        IsHitTestVisible = false;
        Use("Ti.Primary", "Ti.EdgeSoft", "Ti.OnPrimary");
    }

    public Brush? Ink => (Brush?)GetValue(InkProperty);
    public Brush? Pale => (Brush?)GetValue(PaleProperty);
    public Brush? OnInk => (Brush?)GetValue(OnInkProperty);

    protected void Use(string ink, string pale, string onInk)
    {
        SetResourceReference(InkProperty, ink);
        SetResourceReference(PaleProperty, pale);
        SetResourceReference(OnInkProperty, onInk);
    }

    protected static Pen NewPen(Brush? brush, double thickness) => new(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    protected static Geometry Shape(string path) => Geometry.Parse(path);

    /// <summary>On a whole pixel of the screen, whatever its scale: a mark of a scale must not be blurred.</summary>
    protected double Snap(double value)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return Math.Round(value * scale) / scale;
    }
}

/// <summary>How a step went. The shape tells it, not only the colour.</summary>
internal sealed class StepMark : Drawn
{
    private const int Positions = 8;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private StepState _state;
    private int _position;

    public StepMark(StepState state)
    {
        (Width, Height) = (16, 16);
        // Eight positions and not a continuous turn: over Remote Desktop each of them is a small picture to send.
        _timer.Interval = TimeSpan.FromMilliseconds(SystemParameters.IsRemoteSession ? 500 : 125);
        _timer.Tick += (_, _) =>
        {
            _position = (_position + 1) % Positions;
            InvalidateVisual();
        };
        Loaded += (_, _) => Turn();
        Unloaded += (_, _) => _timer.Stop();
        State = state;
    }

    public StepState State
    {
        get => _state;
        set
        {
            _state = value;
            Use(value switch
            {
                StepState.Done => "Ti.Good",
                StepState.Warning => "Ti.Warning",
                StepState.Problem => "Ti.Danger",
                StepState.Undone => "Ti.Muted",
                StepState.Planned or StepState.Skipped => "Ti.Edge",
                _ => "Ti.Primary",
            }, "Ti.Track", "Ti.Surface");
            Turn();
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var center = new Point(8, 8);
        switch (_state)
        {
            case StepState.Planned:
                drawingContext.DrawEllipse(null, new Pen(Ink, 1.2), center, 4.4, 4.4);
                break;
            case StepState.Skipped:
                drawingContext.DrawLine(NewPen(Ink, 1.4), new Point(4.5, 8), new Point(11.5, 8));
                break;
            case StepState.Running:
                drawingContext.DrawEllipse(null, new Pen(Pale, 2), center, 6.4, 6.4);
                drawingContext.PushTransform(new RotateTransform(_position * 360d / Positions, 8, 8));
                drawingContext.DrawGeometry(null, NewPen(Ink, 2), Shape("M 8,1.6 A 6.4,6.4 0 0 1 14.4,8"));
                drawingContext.Pop();
                break;
            case StepState.Done:
                drawingContext.DrawGeometry(null, NewPen(Ink, 1.8), Shape("M 2.8,8.6 L 6.4,12 L 13.2,4.4"));
                break;
            case StepState.Undone:
                drawingContext.DrawGeometry(null, NewPen(Ink, 1.4), Shape("M 5.6,3 L 2.8,5.8 L 5.6,8.6 M 2.8,5.8 L 9.6,5.8 A 3.4,3.4 0 0 1 9.6,12.6 L 6,12.6"));
                break;
            case StepState.Warning:
                drawingContext.DrawGeometry(Ink, NewPen(Ink, 1.4), Shape("M 8,1.8 L 14.8,13.8 L 1.2,13.8 Z"));
                drawingContext.DrawLine(NewPen(OnInk, 1.6), new Point(8, 6.2), new Point(8, 9.4));
                drawingContext.DrawEllipse(OnInk, null, new Point(8, 11.9), 0.95, 0.95);
                break;
            case StepState.Problem:
                drawingContext.DrawEllipse(Ink, null, center, 7.4, 7.4);
                drawingContext.DrawGeometry(null, NewPen(OnInk, 1.7), Shape("M 5.3,5.3 L 10.7,10.7 M 10.7,5.3 L 5.3,10.7"));
                break;
        }
    }

    private void Turn()
    {
        if (_state == StepState.Running && IsLoaded && SystemParameters.ClientAreaAnimation)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
}

/// <summary>The round mark of a finished run.</summary>
internal sealed class ResultMark : Drawn
{
    private readonly bool _isGood;

    public ResultMark(Tone tone)
    {
        (Width, Height, _isGood) = (40, 40, tone == Tone.Good);
        Use(Theme.Brush(tone), "Ti.Track", "Ti.Surface");
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawEllipse(Ink, null, new Point(20, 20), 20, 20);
        drawingContext.DrawGeometry(null, NewPen(OnInk, 3), Shape(_isGood ? "M 11.5,20.8 L 17.4,26.4 L 28.6,14.2" : "M 13.8,13.8 L 26.2,26.2 M 26.2,13.8 L 13.8,26.2"));
    }
}

/// <summary>The gauge of the icon, small.</summary>
internal sealed class ProductMark : Drawn
{
    public ProductMark() => (Width, Height) = (30, 30);

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawRoundedRectangle(Ink, null, new Rect(0, 0, 30, 30), 5, 5);
        drawingContext.DrawGeometry(null, NewPen(OnInk, 1.8), Shape("M 7.2,20.2 A 9,9 0 1 1 22.8,20.2"));
        drawingContext.DrawLine(NewPen(OnInk, 1.8), new Point(15, 16), new Point(19.4, 11.2));
        drawingContext.DrawEllipse(OnInk, null, new Point(15, 16), 2, 2);
    }
}

/// <summary>
/// The pages as marks on a measuring scale, with an index on the present one. Between two pages there are four small marks.
/// The names are written by <see cref="StepRail"/>.
/// </summary>
internal sealed class RailScale : Drawn
{
    private const int Parts = 5;
    private const double Axis = 10;

    public RailScale(int count, int current, double pitch)
    {
        (Count, Current, Pitch, Width) = (count, current, pitch, 32);
        Height = pitch * count;
    }

    private int Count { get; }
    private int Current { get; }
    private double Pitch { get; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var thin = 1d;
        for (var i = 0; i < ((Count - 1) * Parts) + 1; i++)
        {
            var isPage = i % Parts == 0;
            var isPast = i <= Current * Parts;
            var y = Snap((Pitch / 2) + (i * Pitch / Parts));
            var isCurrent = i == Current * Parts;
            drawingContext.DrawRectangle(isPast ? Ink : Pale, null, new Rect(Snap(Axis), y - (isCurrent ? 1 : 0), isCurrent ? 20 : isPage ? 14 : 6, isCurrent ? 2 : thin));
        }

        var (top, now, bottom) = (Snap(Pitch / 2), Snap((Current + 0.5) * Pitch), Snap((Count - 0.5) * Pitch));
        drawingContext.DrawRectangle(Pale, null, new Rect(Snap(Axis), now, thin, bottom - now + thin));
        drawingContext.DrawRectangle(Ink, null, new Rect(Snap(Axis), top, thin, now - top + thin));
        drawingContext.DrawGeometry(Ink, null, Shape(FormattableString.Invariant($"M {Axis - 3},{now} l -7,-4.5 l 0,9 Z")));
    }
}

/// <summary>A scale with a mark for each step of the run, above the bar of the progress.</summary>
internal sealed class StepScale : Drawn
{
    private const double Tall = 9;
    private const double Low = 4;
    private readonly FontFamily _font = new("Consolas");
    private int _steps = 1;
    private int _done;

    public StepScale() => Height = 26;

    public int Steps
    {
        get => _steps;
        set
        {
            _steps = Math.Max(1, value);
            InvalidateVisual();
        }
    }

    public int Done
    {
        get => _done;
        set
        {
            _done = Math.Clamp(value, 0, _steps);
            InvalidateVisual();
        }
    }

    public void Color(string ink) => Use(ink, "Ti.EdgeSoft", "Ti.Muted");

    protected override void OnRender(DrawingContext drawingContext)
    {
        var parts = ActualWidth / _steps > 30 ? 5 : 1;
        var numbered = _steps <= 8 ? 1 : 5;
        var last = _steps * parts;
        for (var i = 0; i <= last; i++)
        {
            var x = Math.Min(Snap(i * ActualWidth / last), Snap(ActualWidth) - 1);
            var isStep = i % parts == 0;
            var step = i / parts;
            var height = isStep ? (step % numbered == 0 ? Tall : Tall - 2) : Low;
            drawingContext.DrawRectangle(i <= _done * parts ? Ink : Pale, null, new Rect(x, ActualHeight - height, 1, height));
            if (isStep && step % numbered == 0)
            {
                var text = new FormattedText(step.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(_font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11.5, OnInk, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var left = i == 0 ? 0 : i == last ? ActualWidth - text.Width : x - (text.Width / 2);
                drawingContext.DrawText(text, new Point(left, 0));
            }
        }
    }
}
