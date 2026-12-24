using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ToolsInventory.Setup.Wizard;

/// <summary>A command at work: how far it is, what counts, and its steps. Or, on request, the lines as the silent mode writes them.</summary>
internal sealed class RunView : Grid
{
    /// <summary>More are only in the list: the ones above it must be read at a glance.</summary>
    private const int MostProblems = 3;
    private readonly StackPanel _top = new() { Margin = new Thickness(Shell.PageMargin.Left, 0, Shell.PageMargin.Right, 0) };
    private readonly ContentControl _callout = new() { Focusable = false };
    private readonly ProgressPanel _progress = new() { Margin = new Thickness(0, 0, 0, 14), Visibility = Visibility.Collapsed };
    private readonly ContentControl _below = new() { Focusable = false };
    private readonly TextBox _output = new TextBox { Margin = new Thickness(Shell.PageMargin.Left, 0, Shell.PageMargin.Right, 20) }.Styled("Ti.Log").Named("Dettaglio tecnico");
    private readonly StringBuilder _text = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _watch = new();
    private FrameworkElement _outcome;
    private bool _isCounted;

    public RunView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        _top.Children.Add(_callout);
        _top.Children.Add(_progress);
        Children.Add(_top);
        Children.Add(_below.At(row: 1));
        _outcome = Steps;
        _timer.Tick += (_, _) => ShowProgress();
        ShowDetails(false);
    }

    public StepList Steps { get; } = new() { RowsMargin = new Thickness(Shell.PageMargin.Left, 0, Shell.PageMargin.Right, 14) };

    public string Details => _text.ToString();

    public bool AreDetailsShown { get; private set; }

    /// <summary>Something to say to the command before it runs.</summary>
    public void AddOption(CheckBox option)
    {
        ArgumentNullException.ThrowIfNull(option);
        option.Margin = new Thickness(0, 0, 0, 12);
        _top.Children.Insert(1, option);
    }

    /// <param name="keepPlan">The steps planned are those that will be done: their rows stay, and change one at a time.</param>
    public void Start(bool keepPlan)
    {
        if (!keepPlan)
        {
            Steps.Clear();
        }

        _isCounted = keepPlan;
        _text.Clear();
        _output.Clear();
        _callout.Content = null;
        _outcome = Steps;
        _watch.Restart();
        _timer.Start();
        ShowProgress();
        _progress.Visibility = Visibility.Visible;
    }

    public void Append(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _text.AppendLine(line);
        _output.AppendText(line + Environment.NewLine);
        Steps.Add(EngineLine.Parse(line));
        ShowProgress();
    }

    /// <summary>The steps are done: what comes now are the checks of what is on the server.</summary>
    public void StartVerification()
    {
        Steps.Finish(well: true);
        Steps.StartVerification();
        _isCounted = false;
        ShowProgress();
    }

    /// <summary>The plan is ready, or something prevents it.</summary>
    public void Stop(bool isReady)
    {
        _watch.Stop();
        _timer.Stop();
        _progress.Visibility = Visibility.Collapsed;
        if (!isReady)
        {
            Steps.ShowWhatCounts();
        }
    }

    /// <param name="done">Without errors.</param>
    /// <param name="next">What to do now, in order.</param>
    public void Conclude(bool done, IReadOnlyList<string> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        Steps.Finish(done);
        Stop(isReady: true);
        if (!done)
        {
            _callout.Content = Steps.Problems is { Count: > 0 } problems ? NewCallout(problems) : null;
            Steps.Stop();
            Steps.ShowWhatCounts();
        }
        else if (next.Count > 0)
        {
            _outcome = Shell.Scrolling(NewSuccess(next), hasInputs: false);
        }

        ShowDetails(false);
    }

    public void ShowDetails(bool isShown)
    {
        AreDetailsShown = isShown;
        _top.Visibility = isShown ? Visibility.Collapsed : Visibility.Visible;
        _below.Content = isShown ? _output : _outcome;
    }

    private void ShowProgress()
    {
        var (total, finished, current) = Steps.Progress;
        _progress.Show(_isCounted ? total : 0, finished, current ?? "", _watch.Elapsed);
    }

    private static Callout NewCallout(IReadOnlyList<(string Text, string Reason)> problems)
    {
        var margin = new Thickness(0, 0, 0, 16);
        if (problems is [var (text, reason)] && reason.Length > 0)
        {
            return new Callout(reason, Tone.Danger, text) { Margin = margin };
        }

        var lines = problems.Take(MostProblems).Select(p => p.Reason.Length > 0 ? $"{p.Text}: {p.Reason}" : p.Text).ToList();
        if (problems.Count > MostProblems)
        {
            lines.Add($"Nell'elenco ce ne sono altri: {problems.Count - MostProblems}.");
        }

        return new Callout(string.Join(Environment.NewLine, lines), Tone.Danger) { Margin = margin };
    }

    private StackPanel NewSuccess(IReadOnlyList<string> next)
    {
        var (_, finished, _) = Steps.Progress;
        var (passed, warnings) = Steps.Verified;
        var facts = new Facts([
            .. finished > 0 ? [("Passi completati", finished.ToString(CultureInfo.InvariantCulture))] : Array.Empty<(string, string)>(),
            ("Durata", _watch.Elapsed.TotalMinutes >= 1 ? $"{(int)_watch.Elapsed.TotalMinutes} min {_watch.Elapsed.Seconds} s" : $"{Math.Max(1, (int)_watch.Elapsed.TotalSeconds)} s"),
            ("Verifica", $"{passed} controlli superati"),
        ])
        { VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        row.Children.Add(new ResultMark(Tone.Good) { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(facts);

        var page = new StackPanel();
        page.Children.Add(new Border { Child = row, Padding = new Thickness(20, 18, 20, 18) }.Styled("Ti.Callout.Good"));
        if (warnings.Count > 0)
        {
            page.Children.Add(new Callout(string.Join(Environment.NewLine, warnings), Tone.Warning) { Margin = new Thickness(0, 14, 0, 0) });
        }

        page.Children.Add(new NextSteps("Prossimi passi", next) { Margin = new Thickness(0, 24, 0, 0) });
        return page;
    }
}
