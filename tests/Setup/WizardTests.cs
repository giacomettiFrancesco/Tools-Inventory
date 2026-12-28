using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Wizard;
using Xunit;

namespace ToolsInventory.Tests.Setup;

[Trait("Req", "FR-070")]
public class WizardTests
{
    private static readonly SetupAnswers Sample = new()
    {
        SiteHost = "strumenti.example.invalid",
        CertificateThumbprint = "",
        WebAccount = @"EXAMPLE\web$",
        JobsAccount = @"EXAMPLE\jobs$",
        AdministratorsGroup = @"EXAMPLE\Amministratori TI",
        SqlServer = "sql01.example.invalid,1433",
        Database = "Strumenti",
        InstallDirectory = @"D:\Programmi\ToolsInventory",
        DataDirectory = @"D:\Dati\ToolsInventory",
        AllowUntrustedSqlCertificate = true,
        AllowUnencryptedMail = true,
        SecretsGroup = @"EXAMPLE\Account TI",
    };

    [Fact]
    public void The_window_gives_back_exactly_the_answers_it_receives() => OnWindowsThread(() =>
    {
        var window = NewWindow();
        window.Fill(Sample);
        Assert.Equal(Sample, window.Answers() with { AllowedSqlPorts = Sample.AllowedSqlPorts, AllowedMailPorts = Sample.AllowedMailPorts });
        // The window never offers the test environment: it can only be asked for in the answers file.
        Assert.False(window.Answers().TestEnvironment);
    });

    [Theory]
    [InlineData(1000, 700)]
    [InlineData(Shell.SmallestWidth, Shell.SmallestHeight)]
    [Trait("Req", "FR-071")]
    [Trait("Req", "FR-072")]
    [Trait("Req", "FR-073")]
    public void Every_page_can_be_read_and_used_and_asks_only_what_can_change(double width, double height) => OnWindowsThread(() =>
    {
        var window = NewWindow();
        (window.Width, window.Height) = (width, height);
        RequireUsable(window, $"{width}-scelta");
        var folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;
        try
        {
            var journal = new SetupJournal(Path.Combine(folder, "setup", "journal.json"), Sample);
            var onNewServer = WizardWindow.ChoicesFor(journal, "2.0.0");
            Assert.Equal(["install", "attach", "attach"], onNewServer.Select(c => c.Command));
            journal.Started("files");
            journal.Completed("1.0.0");
            var installed = WizardWindow.ChoicesFor(journal, "2.0.0");
            Assert.Equal(["update", "activate", "configure", "move-database", "verify", "uninstall"], installed.Select(c => c.Command)); // Nothing to go back to.
            Assert.DoesNotContain(WizardWindow.ChoicesFor(journal, "1.0.0"), c => c.Command == "update");

            string[] all =
            [
                "siteHost", "certificateThumbprint", "installDirectory", "dataDirectory", "allowUnencryptedMail", "webAccount", "jobsAccount", "administratorsGroup",
                "secretsGroup", "sqlServer", "database", "backupDirectory", "allowUntrustedSqlCertificate",
            ];
            string[] always = [FieldProblems.SignIn, "trial"]; // Not values of the installation.
            foreach (var (choice, expected) in new[] { (onNewServer[0], all), (onNewServer[1], all), (onNewServer[2], all), (installed[2], installed[2].Editable!), (installed[3], installed[3].Editable!) })
            {
                window.Open(choice);
                window.Fill(Sample);
                var asked = new List<string>();
                foreach (var page in WizardWindow.PagesOf(choice))
                {
                    var rows = window.OpenPage(page);
                    Pump();
                    asked.AddRange(rows.Select(r => r.Key));
                    Assert.All(rows, r => Assert.True(r.IsVisible && r.Input.IsEnabled, r.Key));
                    RequireUsable(window, $"{width}-{choice.Command}-{page}");
                }

                Assert.Equal(expected.Order(), asked.Except(always).Order());
                Assert.Equal(asked.Count, asked.Distinct().Count());
            }

            // Where there is nothing to ask, nothing is asked.
            Assert.All(installed.Where(c => c.Editable is []), c => Assert.DoesNotContain(WizardWindow.PagesOf(c), p => p is WizardWindow.Page.Site or WizardWindow.Page.Accounts or WizardWindow.Page.Database));

            // While something is half done, only what puts it right.
            journal.Begin(new ServerChange { Kind = ChangeKind.Update, Answers = Sample, Version = "2.0.0" });
            Assert.Equal(["rollback", "uninstall"], WizardWindow.ChoicesFor(journal, "2.0.0").Select(c => c.Command));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void Enter_goes_on_and_never_closes_the_window_nor_starts_a_command() => OnWindowsThread(() =>
    {
        var window = NewWindow();
        Assert.IsType<RadioButton>(FocusManager.GetFocusedElement(window));
        window.Open(NewInstallation);
        foreach (var page in WizardWindow.PagesOf(NewInstallation).Skip(1))
        {
            window.OpenPage(page);
            Pump();
            var onEnter = All<Button>(window).Where(b => b is { IsVisible: true, IsDefault: true }).Select(NameOf).ToList();
            var focused = Assert.IsAssignableFrom<Control>(FocusManager.GetFocusedElement(window));
            if (page is WizardWindow.Page.Checks or WizardWindow.Page.Result)
            {
                Assert.Empty(onEnter);
                Assert.True(NameOf(focused) is "Indietro" or "Torna all'inizio", NameOf(focused));
            }
            else
            {
                Assert.Equal(["Avanti"], onEnter);
                Assert.IsType<TextBox>(focused);
            }
        }
    });

    [Fact]
    public void A_wrong_value_is_marked_where_it_is_written() => OnWindowsThread(() =>
    {
        var window = NewWindow();
        window.Open(NewInstallation);
        window.Fill(Sample with { SiteHost = "10.0.0.5", JobsAccount = Sample.WebAccount, SqlSetupLogin = "installatore", BackupDirectory = "copie" });
        Assert.Equal(["siteHost", "certificateThumbprint"], Marked(WizardWindow.Page.Site));
        Assert.Equal(["webAccount", "jobsAccount"], Marked(WizardWindow.Page.Accounts));
        // A password towards a server that nobody has verified: not even the trial of the connection starts.
        Assert.Equal(["backupDirectory", "allowUntrustedSqlCertificate"], Marked(WizardWindow.Page.Database));

        IEnumerable<string> Marked(WizardWindow.Page page)
        {
            var rows = window.OpenPage(page);
            Assert.True(window.MarkProblemsOf(page));
            Pump();
            RequireUsable(window, $"errori-{page}");
            var marked = rows.Where(r => r.Problem is not null).ToList();
            Assert.All(marked, r => Assert.Contains(r.Problem!, Texts(window), StringComparison.Ordinal));
            return [.. marked.Select(r => r.Key)];
        }
    });

    [Fact]
    public void Every_problem_of_the_answers_names_the_fields_it_concerns()
    {
        var wrong = Sample with
        {
            SiteName = "-",
            SiteHost = "",
            BindAddress = "x",
            HttpPort = 0,
            WebAccount = "x",
            JobsAccount = "x",
            AdministratorsGroup = "x",
            SecretsGroup = "x",
            SqlServer = ";",
            Database = "1",
            AllowedMailPorts = [],
            InstallDirectory = "x",
            BackupDirectory = "x",
            SqlSetupLogin = "a b",
            SqlWebLogin = "sa",
        };
        var problems = FieldProblems.Of(wrong);
        Assert.Equal(wrong.Problems().Count, problems.Count);
        var fields = Sample.With([]).ToJson();
        Assert.All(problems.Where(p => p.Keys.Count > 0), p => Assert.All(p.Keys, k => Assert.True(k == FieldProblems.SignIn || fields.Contains($"\"{k}\"", StringComparison.Ordinal), k)));
        // One sentence has no field in front: it cannot come from the window, where the two logins need the box that allows them.
        Assert.Single(problems, p => p.Keys.Count == 0);
        Assert.Equal("Serve un nome DNS, perché Kerberos non funziona con un indirizzo IP.", problems.Single(p => p.Keys is ["siteHost"]).Text);
    }

    [Theory]
    [InlineData("[previsto] Sito", LineKind.Planned, "Sito")]
    [InlineData("[controllo] serve altro", LineKind.Problem, "Serve altro")]
    [InlineData("[OK        ] Database: pronto", LineKind.Done, "Database: pronto")]
    [InlineData("[ERRORE    ] Database: fermo", LineKind.Problem, "Database: fermo")]
    [InlineData("[ATTENZIONE] Posta: spenta", LineKind.Warning, "Posta: spenta")]
    [InlineData("[scarico] 10 MB di 110", LineKind.Text, "Download: 10 MB di 110")]
    [InlineData("[altro] testo", LineKind.Text, "[altro] testo")]
    [InlineData("Copia in x", LineKind.Text, "Copia in x")]
    internal void The_lines_of_the_engine_are_understood(string line, LineKind kind, string text) => Assert.Equal(new EngineLine(kind, text), EngineLine.Parse(line));

    [Fact]
    public void The_list_tells_how_every_step_has_gone() => OnWindowsThread(() =>
    {
        var list = new StepList();
        using (var writer = new LineWriter(l => list.Add(EngineLine.Parse(l))))
        {
            string[] steps = ["Uno", "Due", "Tre"];
            foreach (var step in steps)
            {
                writer.WriteLine($"[previsto] {step}");
            }

            Assert.Equal(steps, list.Planned);
            writer.Write("[eseguo] Uno\r\n[eseg");
            writer.WriteLine("uo] Due");
            Assert.Equal([StepState.Done, StepState.Running, StepState.Planned], list.Rows.Select(r => r.State));
            Assert.Equal((3, 1, "Due"), list.Progress);
            writer.WriteLine("[errore] Due: è pieno");
            writer.WriteLine();
            writer.WriteLine("[annullo] Due");
            writer.WriteLine("[annullo] Uno");
        }

        // One row for each step, whatever has happened to it.
        Assert.Equal([(StepState.Undone, "Uno"), (StepState.Problem, "Due"), (StepState.Skipped, "Tre")], list.Rows);
        Assert.Equal([("Due", "è pieno")], list.Problems);
        list.Clear();
        Assert.Empty(list.Rows);
    });

    [Fact]
    public void What_must_be_known_is_told_also_when_all_is_well() => OnWindowsThread(() =>
    {
        var view = new RunView();
        view.Start(keepPlan: false);
        view.Append("[eseguo] Sito");
        view.StartVerification();
        view.Append("[OK        ] Sito: risponde");
        view.Append("[ATTENZIONE] SQL Server: certificato non verificato");
        view.Conclude(done: true, ["Apri il sito."]);
        var window = Open(new Window { Content = view });
        Assert.Contains("1 controlli superati", Texts(window), StringComparison.Ordinal);
        Assert.Contains("SQL Server: certificato non verificato", Texts(window), StringComparison.Ordinal);
        Assert.Contains("[eseguo] Sito", view.Details, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(Key.Enter, false, true)]
    [InlineData(Key.Escape, false, false)]
    [InlineData(Key.Enter, true, null)]
    [InlineData(Key.Escape, true, false)]
    public void A_question_is_answered_from_the_keyboard(Key key, bool startsOnNo, bool? expected) => OnWindowsThread(() =>
    {
        var shell = new Shell();
        var window = new Window();
        Theme.Apply(window.Resources);
        shell.Attach(window);
        Open(window);
        var card = new MessageDialog("Domanda", "Testo", Tone.Warning, "Sì", "No", startsOnNo);
        var asked = shell.AskAsync(card);
        Pump();
        card.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(card)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        Pump();
        Assert.Equal(expected, card.Answer.IsCompleted ? card.Answer.GetAwaiter().GetResult() : null);
        Assert.Equal(expected is not null, asked.IsCompleted);
    });

    /// <summary>WCAG AA: 4.5 for a text, 3 for what is drawn.</summary>
    [Fact]
    public void The_colours_can_be_read() => OnWindowsThread(() =>
    {
        var resources = new ResourceDictionary();
        Theme.Apply(resources, highContrast: false);
        string[] papers = ["Surface", "Canvas", "Selected", "Hover", "Pressed", "GoodFill", "WarningFill", "DangerFill"];
        (string Ink, string Paper, double Least)[] pairs =
        [
            .. papers.Select(p => ("Text", p, 4.5)), .. papers.Take(6).Select(p => ("Muted", p, 4.5)), .. papers.Take(5).Select(p => ("Primary", p, 4.5)),
            ("OnPrimary", "Primary", 4.5), ("OnPrimary", "PrimaryHover", 4.5), ("OnPrimary", "PrimaryPressed", 4.5), ("OnPrimary", "DangerButton", 4.5), ("Danger", "Surface", 4.5), ("Danger", "DangerFill", 4.5),
            ("Good", "GoodFill", 3), ("Warning", "WarningFill", 3), ("Edge", "Surface", 3), ("Focus", "Surface", 3), ("Primary", "Track", 3),
        ];
        Assert.All(pairs, p => Assert.True(Contrast(Of(p.Ink), Of(p.Paper)) >= p.Least, $"{p.Ink} on {p.Paper}: {Contrast(Of(p.Ink), Of(p.Paper)):0.0}"));

        Color Of(string name) => ((SolidColorBrush)resources[$"Ti.{name}"]).Color;

        static double Contrast(Color a, Color b) => (Math.Max(Light(a), Light(b)) + 0.05) / (Math.Min(Light(a), Light(b)) + 0.05);

        static double Light(Color c) => (0.2126 * Part(c.R)) + (0.7152 * Part(c.G)) + (0.0722 * Part(c.B));

        static double Part(byte channel) => channel / 255d is var value && value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    });

    private static WizardWindow.Choice NewInstallation => WizardWindow.ChoicesFor(new SetupJournal(Path.Combine(Path.GetTempPath(), $"TI-Test-{Guid.NewGuid():N}", "journal.json")), null)[0];

    private static WizardWindow NewWindow() => Open(new WizardWindow(null));

    /// <summary>Outside of the screen.</summary>
    internal static T Open<T>(T window) where T : Window
    {
        (window.ShowInTaskbar, window.ShowActivated, window.WindowStartupLocation, window.Left, window.Top) = (false, false, WindowStartupLocation.Manual, -9000, -9000);
        window.Show();
        Pump();
        return window;
    }

    /// <summary>Until there is nothing left to do.</summary>
    internal static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    /// <summary>Every control has a name for who cannot see it and a sign of the focus, no text is cut, and the buttons are always there.</summary>
    private static void RequireUsable(WizardWindow window, string name)
    {
        Pump();
        foreach (var control in All<Control>(window).Where(c => c is { IsVisible: true, Focusable: true }))
        {
            Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(control)?.GetName()), $"{name}: {control.GetType().Name} has no name.");
            Assert.True(control is TextBox or ComboBox or PasswordBox || control.FocusVisualStyle is not null, $"{name}: {NameOf(control)} does not show the focus.");
        }

        var area = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
        foreach (var button in All<Button>(window).Where(b => b.IsVisible && NameOf(b) is "Avanti" or "Indietro" or "Chiudi" or "Riprova" && b.IsVisible))
        {
            Assert.True(area.Contains(button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize))), $"{name}: {NameOf(button)} is outside the window.");
        }

        foreach (var text in All<TextBlock>(window).Where(t => t is { IsVisible: true, ActualWidth: > 0, TextTrimming: TextTrimming.None }))
        {
            var needed = new TextBlock { FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, LineHeight = text.LineHeight, LineStackingStrategy = text.LineStackingStrategy, TextWrapping = text.TextWrapping };
            foreach (var run in text.Inlines.OfType<Run>())
            {
                needed.Inlines.Add(new Run(run.Text) { FontFamily = run.FontFamily, FontWeight = run.FontWeight });
            }

            needed.Measure(new Size(text.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : text.ActualWidth + 0.5, double.PositiveInfinity));
            Assert.True(needed.DesiredSize.Height <= text.ActualHeight + 1 && needed.DesiredSize.Width <= text.ActualWidth + 1.5, $"{name}: \"{TextOf(text)}\" is cut.");
        }

        Save(window, name);
    }

    internal static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("TI_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Pump();
            var content = (FrameworkElement)window.Content;
            const int scale = 2;
            var picture = new RenderTargetBitmap((int)(content.ActualWidth * scale), (int)(content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            picture.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var stream = File.Create(Path.Combine(folder, $"wizard-{name}.png"));
            encoder.Save(stream);
        }
    }

    internal static string NameOf(DependencyObject element) => AutomationProperties.GetName(element);

    private static string TextOf(TextBlock text) => text.Inlines.Count == 0 ? text.Text : string.Concat(text.Inlines.OfType<Run>().Select(r => r.Text));

    internal static string Texts(Window window) => string.Join(" | ", All<TextBlock>(window).Where(t => t.IsVisible).Select(TextOf));

    internal static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            foreach (var found in All<T>(child).Prepend(child as T).OfType<T>())
            {
                yield return found;
            }
        }
    }

    /// <summary>One at a time: the windows of every thread share some tables of Windows, that two threads together can corrupt.</summary>
    private static readonly Lock Windows = new();

    internal static void OnWindowsThread(Action action)
    {
        lock (Windows)
        {
            RunOnWindowsThread(action);
        }
    }

    private static void RunOnWindowsThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            // Also where nobody is looking at a screen.
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                action();
            }
#pragma warning disable CA1031 // Carried to the test thread below.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failure = error;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown(); // It also closes the windows.
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }
}
