namespace ToolsInventory.Setup.Wizard;

/// <summary>What the engine does, one row for each step, with a mark that tells how it went.</summary>
internal sealed class StepList : Panel
{
    private const int MarkWidth = 28;
    private readonly TableLayoutPanel _rows = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
    private readonly Font _marks = new("Segoe UI Symbol", 10.5f);
    private (Label Mark, Label Text)? _running;

    public StepList()
    {
        (Dock, AutoScroll, AccessibleName) = (DockStyle.Fill, true, "Avanzamento");
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_rows);
    }

    /// <summary>What has gone wrong, in the order in which it happened.</summary>
    public IReadOnlyList<string> Problems => [.. Lines.Where(l => l.Kind == LineKind.Problem).Select(l => l.Text)];

    /// <summary>As they are shown now.</summary>
    public IReadOnlyList<EngineLine> Lines => [.. _rows.Controls.OfType<Label>().Where(l => l.Tag is LineKind).Select(l => new EngineLine((LineKind)l.Tag!, l.Text))];

    public void Clear()
    {
        _running = null;
        foreach (var control in _rows.Controls.Cast<Control>().ToList())
        {
            control.Dispose(); // It also takes it away.
        }

        _rows.RowCount = 0;
    }

    public void Add(EngineLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Text.Length == 0)
        {
            return;
        }

        if (line.Kind == LineKind.Problem && _running is { } failed && line.Text.StartsWith(failed.Text.Text, StringComparison.Ordinal))
        {
            failed.Text.Text = line.Text; // The step that was at work, with the reason.
            Finish(well: false);
            return;
        }

        if (line.Kind is LineKind.Running or LineKind.Undone or LineKind.Problem)
        {
            Finish(line.Kind == LineKind.Running); // The one before is over, well or badly.
        }

        var mark = new Label { AutoSize = true, Font = _marks, MinimumSize = new Size(LogicalToDeviceUnits(MarkWidth), 0), Margin = new Padding(0, 3, 0, 3) };
        var text = new Label { AutoSize = true, UseMnemonic = false, Text = line.Text, Margin = new Padding(0, 4, 0, 4), MaximumSize = new Size(TextWidth, 0) };
        Show(mark, text, line.Kind);
        _rows.SuspendLayout();
        _rows.Controls.Add(mark);
        _rows.Controls.Add(text);
        _rows.ResumeLayout();
        _running = line.Kind == LineKind.Running ? (mark, text) : null;
        ScrollControlIntoView(text);
    }

    /// <summary>The step at work is over.</summary>
    public void Finish(bool well)
    {
        if (_running is { } row)
        {
            Show(row.Mark, row.Text, well ? LineKind.Done : LineKind.Problem);
            _running = null;
        }
    }

    /// <summary>To the first problem, or to the beginning.</summary>
    public void ShowWhatCounts()
    {
        if (_rows.Controls.OfType<Label>().Where(l => l.Tag is LineKind).ToList() is { Count: > 0 } lines)
        {
            ScrollControlIntoView(lines.Find(l => l.Tag is LineKind.Problem) ?? lines[0]);
        }
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        foreach (var text in _rows.Controls.OfType<Label>().Where(l => l.Tag is LineKind))
        {
            text.MaximumSize = new Size(TextWidth, 0);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _marks.Dispose();
        }

        base.Dispose(disposing);
    }

    private int TextWidth => Math.Max(100, ClientSize.Width - LogicalToDeviceUnits(MarkWidth) - SystemInformation.VerticalScrollBarWidth);

    private static void Show(Label mark, Label text, LineKind kind)
    {
        (mark.Text, mark.ForeColor, mark.AccessibleName) = kind switch
        {
            LineKind.Planned => ("○", WizardStyle.Muted, "Previsto"),
            LineKind.Running => ("▸", WizardStyle.Primary, "In corso"),
            LineKind.Done => ("✓", WizardStyle.Good, "Fatto"),
            LineKind.Undone => ("↩", WizardStyle.Muted, "Annullato"),
            LineKind.Warning => ("!", WizardStyle.Warning, "Attenzione"),
            LineKind.Problem => ("✗", WizardStyle.Danger, "Da risolvere"),
            _ => ("", WizardStyle.Text, ""),
        };
        text.Tag = kind;
        text.ForeColor = kind switch { LineKind.Problem => WizardStyle.Danger, LineKind.Undone => WizardStyle.Muted, _ => WizardStyle.Text };
    }
}

/// <summary>A framed text that must be read: what has gone wrong, or what to do next.</summary>
internal sealed class Callout : TableLayoutPanel
{
    private readonly Label _text = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(12, 9, 12, 9) };

    public Callout()
    {
        (AutoSize, ColumnCount, Visible, Margin) = (true, 1, false, new Padding(0, 0, 0, 12));
        Controls.Add(_text);
    }

    public string Message => _text.Text;

    public void Show(string message, Color color, int width)
    {
        (_text.Text, _text.ForeColor, _text.AccessibleName) = (message, color, message);
        _text.MaximumSize = new Size(width - _text.Margin.Horizontal, 0);
        BackColor = WizardStyle.Tint(color);
        CellBorderStyle = SystemInformation.HighContrast ? TableLayoutPanelCellBorderStyle.Single : TableLayoutPanelCellBorderStyle.None;
        Visible = message.Length > 0;
    }
}
