using System.Drawing.Imaging;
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
        using var form = new WizardForm(null);
        form.Fill(Sample);
        Assert.Equal(Sample, form.Answers() with { AllowedSqlPorts = Sample.AllowedSqlPorts, AllowedMailPorts = Sample.AllowedMailPorts });
        // The window never offers the test environment: it can only be asked for in the answers file.
        Assert.False(form.Answers().TestEnvironment);
    });

    [Fact]
    [Trait("Req", "FR-071")]
    [Trait("Req", "FR-072")]
    [Trait("Req", "FR-073")]
    public void Every_field_has_an_accessible_name_and_is_visible_and_only_what_can_change_is_asked() => OnWindowsThread(() =>
    {
        using var form = NewForm();
        RequireVisible(form, "scelta");
        var folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;
        try
        {
            var journal = new SetupJournal(Path.Combine(folder, "setup", "journal.json"), Sample);
            var onNewServer = WizardForm.ChoicesFor(journal, "2.0.0");
            Assert.Equal(["install", "attach", "attach"], onNewServer.Select(c => c.Command));
            journal.Started("files");
            journal.Completed("1.0.0");
            var installed = WizardForm.ChoicesFor(journal, "2.0.0");
            Assert.Equal(["update", "activate", "configure", "move-database", "verify", "uninstall"], installed.Select(c => c.Command)); // Nothing to go back to.
            Assert.DoesNotContain(WizardForm.ChoicesFor(journal, "1.0.0"), c => c.Command == "update");

            string[] all =
            [
                "siteHost", "certificateThumbprint", "installDirectory", "dataDirectory", "allowUnencryptedMail", "webAccount", "jobsAccount", "administratorsGroup",
                "secretsGroup", "sqlServer", "database", "backupDirectory", "allowUntrustedSqlCertificate",
            ];
            string[] always = [FieldProblems.SignIn, "trial"]; // Not values of the installation.
            foreach (var (choice, expected) in new[] { (onNewServer[0], all), (onNewServer[1], all), (onNewServer[2], all), (installed[2], installed[2].Editable!), (installed[3], installed[3].Editable!) })
            {
                form.Open(choice);
                form.Fill(Sample);
                var asked = new List<string>();
                foreach (var page in WizardForm.PagesOf(choice))
                {
                    var rows = form.OpenPage(page);
                    asked.AddRange(rows.Select(r => r.Key));
                    Assert.All(rows, r => Assert.True(r.Visible && r.Input.Enabled && (r.Input.AccessibleName ?? r.Input.Text).Length > 0, r.Key));
                    RequireVisible(form, $"{choice.Command}-{page}");
                }

                Assert.Equal(expected.Order(), asked.Except(always).Order());
                Assert.Equal(asked.Count, asked.Distinct().Count());
            }

            // Where there is nothing to ask, nothing is asked.
            Assert.All(installed.Where(c => c.Editable is []), c => Assert.DoesNotContain(WizardForm.PagesOf(c), p => p is WizardForm.Page.Site or WizardForm.Page.Accounts or WizardForm.Page.Database));

            // While something is half done, only what puts it right.
            journal.Begin(new ServerChange { Kind = ChangeKind.Update, Answers = Sample, Version = "2.0.0" });
            Assert.Equal(["rollback", "uninstall"], WizardForm.ChoicesFor(journal, "2.0.0").Select(c => c.Command));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void Enter_goes_on_and_never_closes_the_window_nor_starts_a_command() => OnWindowsThread(() =>
    {
        using var form = NewForm();
        Assert.NotEqual("Chiudi", (form.ActiveControl as Button)?.Text);
        form.Open(NewInstallation);
        foreach (var page in WizardForm.PagesOf(NewInstallation).Skip(1))
        {
            form.OpenPage(page);
            if (page is WizardForm.Page.Checks or WizardForm.Page.Result)
            {
                Assert.Null(form.AcceptButton);
                Assert.True(form.ActiveControl is Button { Text: "Indietro" or "Torna all'inizio" }, form.ActiveControl?.Text);
            }
            else
            {
                Assert.Equal("Avanti", Assert.IsType<Button>(form.AcceptButton).Text);
                Assert.IsType<TextBox>(form.ActiveControl);
            }
        }
    });

    [Fact]
    public void A_wrong_value_is_marked_where_it_is_written() => OnWindowsThread(() =>
    {
        using var form = NewForm();
        form.Open(NewInstallation);
        form.Fill(Sample with { SiteHost = "10.0.0.5", JobsAccount = Sample.WebAccount, SqlSetupLogin = "installatore", BackupDirectory = "copie" });
        Assert.Equal(["siteHost", "certificateThumbprint"], Marked(WizardForm.Page.Site));
        Assert.Equal(["webAccount", "jobsAccount"], Marked(WizardForm.Page.Accounts));
        // A password towards a server that nobody has verified: not even the trial of the connection starts.
        Assert.Equal(["backupDirectory", "allowUntrustedSqlCertificate"], Marked(WizardForm.Page.Database));

        IEnumerable<string> Marked(WizardForm.Page page)
        {
            var rows = form.OpenPage(page);
            Assert.True(form.MarkProblemsOf(page));
            return [.. rows.Where(r => r.Problem is not null).Select(r => r.Key)];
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
    [InlineData("[altro] testo", LineKind.Text, "[altro] testo")]
    [InlineData("Copia in x", LineKind.Text, "Copia in x")]
    internal void The_lines_of_the_engine_are_understood(string line, LineKind kind, string text) => Assert.Equal(new EngineLine(kind, text), EngineLine.Parse(line));

    [Fact]
    public void The_list_tells_how_every_step_has_gone() => OnWindowsThread(() =>
    {
        using var list = new StepList();
        using (var writer = new LineWriter(l => list.Add(EngineLine.Parse(l))))
        {
            writer.Write("[eseguo] Uno\r\n[eseg");
            writer.WriteLine("uo] Due");
            Assert.Equal([LineKind.Done, LineKind.Running], list.Lines.Select(l => l.Kind));
            writer.WriteLine("[errore] Due: è pieno");
            writer.WriteLine();
            writer.WriteLine("[annullo] Uno");
        }

        Assert.Equal([new(LineKind.Done, "Uno"), new(LineKind.Problem, "Due: è pieno"), new(LineKind.Undone, "Uno")], list.Lines);
        Assert.Equal(["Due: è pieno"], list.Problems);
        list.Clear();
        Assert.Empty(list.Lines);
    });

    private static WizardForm.Choice NewInstallation => WizardForm.ChoicesFor(new SetupJournal(Path.Combine(Path.GetTempPath(), $"TI-Test-{Guid.NewGuid():N}", "journal.json")), null)[0];

    private static WizardForm NewForm()
    {
        var form = new WizardForm(null) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000) };
        form.Show();
        return form;
    }

    private static void RequireVisible(WizardForm form, string name)
    {
        System.Windows.Forms.Application.DoEvents();
        foreach (var control in Descendants(form).Where(c => c.Visible && c is TextBox or ComboBox or ButtonBase && c.Visible))
        {
            var area = form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            Assert.True(form.ClientRectangle.Contains(area), $"{control.Text} {control.AccessibleName} is outside the window: {area}.");
        }

        Save(form, name);
    }

    internal static void Save(Form form, string name)
    {
        if (Environment.GetEnvironmentVariable("TI_SCREENSHOTS") is { Length: > 0 } folder)
        {
            System.Windows.Forms.Application.DoEvents();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(folder, $"wizard-{name}.png"), ImageFormat.Png);
        }
    }

    internal static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
    internal static void OnWindowsThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            // As in the real window, where the loop of the messages keeps it: here there is none, and what follows an await would go elsewhere.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            using var context = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(context);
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
