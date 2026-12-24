using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ToolsInventory.Setup.Wizard;

/// <summary>
/// The steps of the engine: first the plan, then the same rows change while it works. Each step has one row, also when it is
/// undone, so the whole run stays on one page.
/// </summary>
internal sealed class StepList : ScrollViewer
{
    private readonly StackPanel _rows = new();
    private readonly List<Row> _all = [];
    private readonly Func<TimeSpan> _clock;
    private Row? _running;
    private int _verification;

    /// <param name="clock">Time since any moment. Null for that of the computer.</param>
    public StepList(Func<TimeSpan>? clock = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _clock = clock ?? (() => watch.Elapsed);
        (VerticalScrollBarVisibility, Content) = (ScrollBarVisibility.Auto, _rows);
        // A style without a name does not reach the classes that derive from its own.
        SetResourceReference(StyleProperty, typeof(ScrollViewer));
        this.Named("Avanzamento").ScrollsByKeys();
    }

    /// <summary>What has gone wrong, in the order in which it happened: the step, and the reason if there is one.</summary>
    public IReadOnlyList<(string Text, string Reason)> Problems => [.. _all.Where(r => r.State == StepState.Problem).Select(r => (r.Text, r.Reason))];

    /// <summary>What has not been done yet.</summary>
    public IReadOnlyList<string> Planned => [.. _all.Where(r => r.State == StepState.Planned).Select(r => r.Text)];

    /// <summary>Of the final verification: how many checks have passed, and what must be known all the same.</summary>
    public (int Passed, IReadOnlyList<string> Warnings) Verified =>
        (_all.Skip(_verification).Count(r => r is { IsStep: false, State: StepState.Done }), [.. _all.Where(r => r.State == StepState.Warning).Select(r => r.Text)]);

    /// <summary>As they are shown now.</summary>
    public IReadOnlyList<(StepState State, string Text)> Rows => [.. _all.Select(r => (r.State, r.Text))];

    /// <summary>The steps to do, and those already finished or at work.</summary>
    public (int Total, int Done, string? Current) Progress => (_all.Count(r => r.IsStep), _all.Count(r => r is { IsStep: true, State: StepState.Done }), _running?.Text);

    /// <summary>Space around the rows: the scroll bar stays outside of it.</summary>
    public Thickness RowsMargin
    {
        get => _rows.Margin;
        set => _rows.Margin = value;
    }

    public void Clear()
    {
        (_running, _verification) = (null, 0);
        _all.Clear();
        _rows.Children.Clear();
    }

    public void Add(EngineLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Text.Length == 0)
        {
            return;
        }

        switch (line.Kind)
        {
            case LineKind.Planned:
                Append(line.Text, StepState.Planned, isStep: true);
                break;
            case LineKind.Running:
                Finish(well: true); // The one before is over.
                // The rows of the plan are in the same order. A step may tell itself in another way once the one before has worked.
                _running = _all.Find(r => r.State == StepState.Planned);
                if (_running is null)
                {
                    _running = Append(line.Text, StepState.Running, isStep: true);
                }
                else
                {
                    _running.Rename(line.Text);
                }

                _running.Begin(_clock());
                _running.BringIntoView();
                break;
            case LineKind.Problem when _running is { } failed && line.Text.StartsWith(failed.Text, StringComparison.Ordinal):
                failed.Fail(line.Text[failed.Text.Length..].TrimStart(':', ' '));
                _running = null;
                Stop();
                break;
            case LineKind.Problem:
                Finish(well: false);
                Append(line.Text, StepState.Problem).BringIntoView();
                break;
            case LineKind.Undone:
                Finish(well: false);
                Stop();
                var made = _all.FindLast(r => r.Text == line.Text && r.State is StepState.Done or StepState.Problem);
                if (made is null)
                {
                    Append(line.Text, StepState.Undone);
                }
                else if (made.State == StepState.Done)
                {
                    made.Undo();
                }

                break;
            default:
                Append(line.Text, line.Kind switch { LineKind.Done => StepState.Done, LineKind.Warning => StepState.Warning, _ => StepState.None });
                break;
        }
    }

    /// <summary>The step at work is over.</summary>
    public void Finish(bool well)
    {
        if (well)
        {
            _running?.End(_clock());
        }
        else
        {
            _running?.Fail("");
        }

        _running = null;
    }

    /// <summary>What comes now is about the whole server, no more a step.</summary>
    public void StartVerification() => _verification = _all.Count;

    /// <summary>What was planned will not be done.</summary>
    public void Stop() => _all.Where(r => r.State == StepState.Planned).ToList().ForEach(r => r.Skip());

    /// <summary>To the first problem, or to the beginning.</summary>
    public void ShowWhatCounts() => (_all.Find(r => r.State == StepState.Problem) ?? _all.FirstOrDefault())?.BringIntoView();

    private Row Append(string text, StepState state, bool isStep = false)
    {
        var row = new Row(isStep ? _all.Count(r => r.IsStep) + 1 : 0, text, state);
        _all.Add(row);
        _rows.Children.Add(row);
        return row;
    }

    private sealed class Row : Border
    {
        private readonly StepMark _mark;
        private readonly TextBlock _name = Theme.Text("");
        private readonly TextBlock _reason = Theme.Text("", "Ti.Body");
        private readonly TextBlock _note = Theme.Text("", "Ti.Note");
        private TimeSpan _began;

        public Row(int number, string text, StepState state)
        {
            (IsStep, CornerRadius, Padding, MinHeight) = (number > 0, new CornerRadius(4), new Thickness(8, 3, 8, 3), 26);
            Margin = new Thickness(-8, 0, -8, 0);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _mark = new StepMark(state) { Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            grid.Children.Add(_mark);
            if (IsStep)
            {
                var index = Theme.Text(number.ToString("00", CultureInfo.InvariantCulture), "Ti.Value", "Ti.Muted");
                index.Margin = new Thickness(0, 0, 12, 0);
                index.FontSize = 12.5;
                grid.Children.Add(index.At(column: 1));
            }

            grid.Children.Add(_name.At(column: 2));
            _note.Margin = new Thickness(16, 2, 0, 0);
            _note.SetResourceReference(TextBlock.FontFamilyProperty, "Ti.Mono");
            grid.Children.Add(_note.At(column: 3));
            _reason.Visibility = Visibility.Collapsed;
            grid.Children.Add(_reason.At(1, 2, 2));
            Child = grid;

            // A problem of the checks: the step, then what is wrong with it.
            if (state == StepState.Problem && text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var end)
            {
                Rename(text[..end]);
                Fail(EngineLine.Sentence(text[(end + 2)..]));
                _name.SetResourceReference(TextBlock.ForegroundProperty, "Ti.Text"); // The mark is red: with several problems it is enough.
                (Padding, Margin, BorderThickness, CornerRadius) = (new Thickness(0, 13, 0, 14), default, new Thickness(0, 0, 0, 1), default);
                SetResourceReference(BorderBrushProperty, "Ti.Line");
                return;
            }

            Rename(text);
            Change(state, "");
        }

        public bool IsStep { get; }
        public StepState State => _mark.State;
        public string Text { get; private set; } = "";
        public string Reason { get; private set; } = "";

        public void Rename(string text)
        {
            Text = text;
            TechnicalText.Write(_name, text);
        }

        public void Begin(TimeSpan now)
        {
            _began = now;
            Change(StepState.Running, "in corso");
            SetResourceReference(BackgroundProperty, "Ti.Selected");
        }

        public void End(TimeSpan now) => Change(StepState.Done, Duration(now - _began));

        public void Undo() => Change(StepState.Undone, "annullato");

        public void Skip() => Change(StepState.Skipped, "non eseguito");

        public void Fail(string reason)
        {
            Reason = reason;
            Change(StepState.Problem, IsStep ? "non riuscito" : "");
            TechnicalText.Write(_reason, reason);
            _reason.Visibility = reason.Length > 0 && !IsStep ? Visibility.Visible : Visibility.Collapsed; // For a step it is written above the list.
        }

        private static string Duration(TimeSpan time) => time.TotalMinutes >= 1
            ? $"{(int)time.TotalMinutes} min {time.Seconds} s"
            : time.TotalSeconds.ToString("0.0", CultureInfo.GetCultureInfo("it-IT")) + " s";

        private void Change(StepState state, string note)
        {
            _mark.State = state;
            _note.Text = note;
            ClearValue(BackgroundProperty);
            _name.FontWeight = state is StepState.Running or StepState.Problem ? FontWeights.SemiBold : FontWeights.Normal;
            var color = state switch { StepState.Problem => "Ti.Danger", StepState.Undone or StepState.Skipped or StepState.Planned when IsStep && note.Length > 0 => "Ti.Muted", _ => "Ti.Text" };
            _name.SetResourceReference(TextBlock.ForegroundProperty, color);
            _note.SetResourceReference(TextBlock.ForegroundProperty, state switch { StepState.Problem => "Ti.Danger", StepState.Running => "Ti.Primary", _ => "Ti.Muted" });
            AutomationProperties.SetName(this, $"{Text}: {Spoken(state)}");
        }

        private static string Spoken(StepState state) => state switch
        {
            StepState.Planned => "previsto",
            StepState.Running => "in corso",
            StepState.Done => "fatto",
            StepState.Undone => "annullato",
            StepState.Skipped => "non eseguito",
            StepState.Warning => "attenzione",
            StepState.Problem => "da risolvere",
            _ => "",
        };
    }
}

/// <summary>How far the run is: the step at work in words, how many are done on a scale with a mark for each, and for how long.</summary>
internal sealed class ProgressPanel : Grid
{
    private readonly TextBlock _done = Theme.Text("0", "Ti.Numeral", "Ti.Primary");
    private readonly TextBlock _total = Theme.Text("", "Ti.Note");
    private readonly TextBlock _current = Theme.Text("", "Ti.Heading");
    private readonly TextBlock _time = Theme.Text("00:00", "Ti.Value");
    private readonly StackPanel _words = new() { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly StepScale _scale = new();
    private readonly ProgressBar _bar = new ProgressBar().Styled("Ti.Progress").Named("Avanzamento");

    public ProgressPanel()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < 3; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        _scale.Color("Ti.Primary");
        Children.Add(_done);
        _words.Children.Add(_total);
        _words.Children.Add(_current);
        Children.Add(_words.At(column: 1));
        _time.FontSize = 20;
        _time.LineHeight = 24;
        _time.TextAlignment = TextAlignment.Right;
        var clock = new StackPanel { Margin = new Thickness(0, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
        clock.Children.Add(Theme.Text("Tempo trascorso", "Ti.Note"));
        clock.Children.Add(_time);
        Children.Add(clock.At(column: 2));
        _scale.Margin = new Thickness(0, 8, 0, 3);
        Children.Add(_scale.At(1, 0, 3));
        Children.Add(_bar.At(2, 0, 3));
    }

    /// <param name="total">Zero when nobody knows how many steps there are.</param>
    /// <param name="done">Finished.</param>
    /// <param name="current">At work now.</param>
    /// <param name="elapsed">Since the beginning.</param>
    public void Show(int total, int done, string current, TimeSpan elapsed)
    {
        var isKnown = total > 0;
        _done.Text = done.ToString(CultureInfo.InvariantCulture);
        _done.Visibility = _scale.Visibility = isKnown ? Visibility.Visible : Visibility.Collapsed;
        _words.Margin = isKnown ? new Thickness(16, 0, 16, 5) : new Thickness(0, 0, 16, 9);
        _total.Text = isKnown ? $"passi completati su {total}" : "Controllo in corso";
        TechnicalText.Write(_current, current);
        _time.Text = elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        (_scale.Steps, _scale.Done) = (total, done);
        (_bar.IsIndeterminate, _bar.Maximum, _bar.Value) = (!isKnown, Math.Max(1, total), done);
    }
}
