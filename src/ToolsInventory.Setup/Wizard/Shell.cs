using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace ToolsInventory.Setup.Wizard;

/// <summary>The frame of the window: on the left where the user is, on the right the page, below the ways out of it.</summary>
internal sealed class Shell : Grid
{
    /// <summary>The smallest size at which every page can be used, with a scroll bar where needed.</summary>
    public const double SmallestWidth = 800;
    public const double SmallestHeight = 540;

    /// <summary>From the edges of the page to what is written in it.</summary>
    public static readonly Thickness PageMargin = new(40, 0, 36, 0);
    private const double RailWidth = 216;
    private readonly Border _rail = new();
    private readonly TextBlock _title = Theme.Text("", "Ti.Title");
    private readonly TextBlock _hint = Theme.Text("", "Ti.Body", "Ti.Muted", new Thickness(0, 3, 0, 0));
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(-11, 0, 0, 0) };
    private readonly StackPanel _moves = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel _caption = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _page = new();
    private Button? _maximize;

    public Shell()
    {
        this.Colored(BackgroundProperty, "Ti.Surface");
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RailWidth) });
        ColumnDefinitions.Add(new ColumnDefinition());

        _rail.BorderThickness = new Thickness(0, 0, 1, 0);
        _rail.Colored(Border.BackgroundProperty, "Ti.Canvas").Colored(Border.BorderBrushProperty, "Ti.Line");
        Children.Add(_rail);

        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _page.RowDefinitions.Add(new RowDefinition());
        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Margin = new Thickness(PageMargin.Left, 38, PageMargin.Right, 18) };
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        header.Children.Add(_title);
        header.Children.Add(FieldRow.Announced(_hint));
        _page.Children.Add(header);
        _page.Children.Add(_body.At(row: 1));

        var bottom = new Grid { Height = 64, Margin = PageMargin };
        bottom.Children.Add(_tools);
        bottom.Children.Add(_moves);
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom };
        footer.Colored(Border.BorderBrushProperty, "Ti.Line");
        _page.Children.Add(footer.At(row: 2));
        Children.Add(_page.At(column: 1));
        Children.Add(_caption.At(column: 1));
    }

    /// <summary>Under the title: a page of values scrolls, a list of steps does it by itself.</summary>
    public UIElement Body
    {
        set => _body.Content = value;
    }

    public void SetTitle(string title, string hint)
    {
        _title.Text = title;
        TechnicalText.Write(_hint, hint);
    }

    /// <summary>What scrolls if it does not fit. The bar is in the margin: nothing moves when it appears.</summary>
    /// <param name="content">The page.</param>
    /// <param name="hasInputs">The Tab key brings into view what it reaches. Without anything to reach the page itself is a stop.</param>
    public static ScrollViewer Scrolling(FrameworkElement content, bool hasInputs = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Margin = new Thickness(PageMargin.Left, 0, PageMargin.Right, 16);
        var viewer = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }.Named("Contenuto della pagina");
        return hasInputs ? viewer : viewer.ScrollsByKeys();
    }

    /// <param name="version">Of this package, or null.</param>
    /// <param name="server">Where Setup is working: with several remote desktops open it is easy to be on the wrong one.</param>
    /// <param name="steps">Names of the pages.</param>
    /// <param name="current">Index of the present one.</param>
    /// <param name="isOver">The last page has nothing left to do.</param>
    public void SetRail(string? version, string server, IReadOnlyList<string> steps, int current, bool isOver = false)
    {
        var product = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        product.Children.Add(Theme.Text("Tools Inventory", "Ti.Heading"));
        product.Children.Add(Theme.Text(version is null ? "" : $"Versione {version}", "Ti.Note"));
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 34, 0, 0) };
        top.Children.Add(new ProductMark());
        top.Children.Add(product);

        var here = new StackPanel { Margin = new Thickness(24, 0, 16, 20) };
        here.Children.Add(Theme.Text("Questo server", "Ti.Note"));
        var name = Theme.Text(server, "Ti.Value");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.ToolTip = server;
        here.Children.Add(name);

        var column = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(here, Dock.Bottom);
        column.Children.Add(top);
        column.Children.Add(here);
        column.Children.Add(new StepRail(steps, current, isOver) { Margin = new Thickness(24, 24, 24, 0), VerticalAlignment = VerticalAlignment.Top });
        _rail.Child = column;
    }

    /// <summary>On the left what helps, on the right where to go. The last one is the way ahead.</summary>
    public void SetButtons(IReadOnlyList<Button> tools, IReadOnlyList<Button> moves)
    {
        Fill(_tools, tools, 4);
        Fill(_moves, moves, 10);

        static void Fill(StackPanel panel, IReadOnlyList<Button> buttons, double gap)
        {
            panel.Children.Clear();
            foreach (var button in buttons)
            {
                button.Margin = new Thickness(panel.Children.Count == 0 ? 0 : gap, 0, 0, 0);
                button.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(button);
            }
        }
    }

    /// <summary>
    /// Makes it the content of a window without the bar of Windows. The window can still be moved, resized, snapped and, from the
    /// keyboard, handled with Alt+Space.
    /// </summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.Content = this;
        window.SnapsToDevicePixels = window.UseLayoutRounding = true;
        FitTo(window, SystemParameters.WorkArea.Size);
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 34, GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = default, ResizeBorderThickness = new Thickness(5), UseAeroCaptionButtons = false });
        ShowCaption(() => window.WindowState = WindowState.Minimized, () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, window.Close);
        window.StateChanged += (_, _) =>
        {
            // A maximized window goes past the edges of the screen by the width of its frame.
            Margin = window.WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : default;
            _maximize!.Content = window.WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        };
    }

    /// <summary>On a small screen it takes what there is. When not even the smallest size fits, everything becomes a little smaller.</summary>
    internal void FitTo(Window window, Size room)
    {
        ArgumentNullException.ThrowIfNull(window);
        var scale = Math.Min(1, Math.Min(room.Width / SmallestWidth, room.Height / SmallestHeight));
        LayoutTransform = scale < 1 ? new System.Windows.Media.ScaleTransform(scale, scale) : null;
        (window.MinWidth, window.MinHeight) = (SmallestWidth * scale, SmallestHeight * scale);
        (window.Width, window.Height) = (Math.Clamp(room.Width, window.MinWidth, 1000), Math.Clamp(room.Height, window.MinHeight, 700));
    }

    internal void ShowCaption(Action minimize, Action maximize, Action close)
    {
        _caption.Children.Clear();
        Add(Glyph.Minimize, "Riduci a icona", minimize);
        _maximize = Add(Glyph.Maximize, "Ingrandisci o ripristina", maximize);
        Add(Glyph.Close, "Chiudi", close).Tag = "close";

        Button Add(string glyph, string name, Action action)
        {
            var button = new Button { Content = glyph }.Styled("Ti.Button.Caption").Named(name);
            button.Click += (_, _) => action();
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            _caption.Children.Add(button);
            return button;
        }
    }

    /// <summary>
    /// A question above the page. It is inside the window, not a window of its own: nothing gets lost behind, and nothing
    /// transparent has to travel over Remote Desktop.
    /// </summary>
    /// <returns>False if the user gives up.</returns>
    public async Task<bool> AskAsync(DialogCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var before = Keyboard.FocusedElement;
        var layer = Lay(card);
        try
        {
            card.Start();
            return await card.Answer;
        }
        finally
        {
            Children.Remove(layer);
            (_page.IsHitTestVisible, _rail.IsHitTestVisible) = (true, true);
            KeyboardNavigation.SetTabNavigation(_page, KeyboardNavigationMode.Continue);
            before?.Focus();
        }
    }

    internal FrameworkElement Lay(DialogCard card)
    {
        var layer = new Grid().Colored(BackgroundProperty, "Ti.Scrim").At(columnSpan: 2);
        layer.Children.Add(card);
        (_page.IsHitTestVisible, _rail.IsHitTestVisible) = (false, false);
        KeyboardNavigation.SetTabNavigation(_page, KeyboardNavigationMode.None);
        Children.Insert(Children.IndexOf(_caption), layer); // The buttons of the window stay above: it can still be moved and put aside.
        return layer;
    }
}

/// <summary>The pages of a command, on a scale.</summary>
internal sealed class StepRail : Grid
{
    private const double Pitch = 50;

    public StepRail(IReadOnlyList<string> steps, int current, bool isOver)
    {
        ArgumentNullException.ThrowIfNull(steps);
        this.Named("Passi");
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var scale = new RailScale(steps.Count, current, Pitch);
        SetRowSpan(scale, Math.Max(1, steps.Count));
        Children.Add(scale);
        for (var i = 0; i < steps.Count; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(Pitch) });
            var isDone = i < current || isOver;
            var isCurrent = i == current;
            var name = Theme.Text(steps[i], isCurrent ? "Ti.Strong" : "Ti.Body", isCurrent ? "Ti.Primary" : i < current ? "Ti.Text" : "Ti.Muted", new Thickness(8, 0, 0, 2));
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Named($"{steps[i]}: {(isDone ? "fatto" : isCurrent ? "in corso" : "da fare")}");
            Children.Add(name.At(i, 1));
            if (isDone)
            {
                Children.Add(new StepMark(StepState.Done) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) }.At(i, 2));
            }
        }
    }
}
