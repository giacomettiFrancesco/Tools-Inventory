using System.Diagnostics;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Wizard;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>The windows at work on this machine, with their buttons pressed as a person would do.</summary>
[Collection("IIS")]
[Trait("Req", "FR-070")]
public sealed class WizardRunTests(Installation installation) : IClassFixture<Installation>
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    [Fact]
    [Trait("Req", "FR-075")]
    public async Task The_windows_install_and_then_verify()
    {
        RequirePackage();
        var other = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20]);
        try
        {
            WizardTests.OnWindowsThread(() =>
            {
                using var form = NewForm(other);
                Choose(form, "Nuova installazione");
                form.Fill(other.Answers); // Also ports and names that only the tests need.
                Press(form, "Avanti");
                Assert.True(Reads(form, "Il sito"));
                Press(form, "Indietro");
                Assert.Equal(other.Answers.ToJson(), form.Answers().ToJson()); // Nothing is lost on the way, not even what the window does not show.
                Press(form, "Avanti");
                Press(form, "Avanti");
                Assert.True(Reads(form, "Account e gruppi"));
                Press(form, "Avanti");
                Assert.True(Reads(form, "Il database"));
                Press(form, "Prova connessione");
                WaitFor(form, () => Reads(form, $"Connesso a SQL Server. Il database {other.Answers.Database} non c'è ancora: lo crea Setup."));
                var database = WizardTests.Descendants(form).OfType<TextBox>().Single(b => b.AccessibleName == "Database");
                database.Text += "x";
                Assert.DoesNotContain("Connesso", Texts(form), StringComparison.Ordinal); // It was about another database.
                database.Text = other.Answers.Database;
                Press(form, "Avanti");
                WaitFor(form, () => Has(form, "Installa"));
                Assert.False(Directory.Exists(other.Answers.InstallDirectory)); // Up to here it has only looked.
                Assert.Null(form.AcceptButton); // Enter pressed once too often does not install.

                Press(form, "Installa");
                WizardTests.Save(form, "avanzamento");
                WaitFor(form, () => Has(form, "Torna all'inizio"));
                WizardTests.Save(form, "fatto");
                Assert.True(Reads(form, "Fatto"), Texts(form));
                Assert.True(Has(form, "Apri il sito"));
                Assert.True(new SetupJournal(other.JournalPath).IsComplete);

                // It finds by itself what it has just installed, also where it is not in the usual folder.
                Press(form, "Torna all'inizio");
                Choose(form, "Verifica");
                Press(form, "Avanti");
                WaitFor(form, () => Has(form, "Torna all'inizio"));
                Assert.True(Reads(form, "Tutto funziona"), Texts(form));
            });
        }
        finally
        {
            Program.Uninstall(other, installation.Log);
            await Installation.RemoveFromSqlAsync(other);
        }
    }

    [Fact]
    public void What_prevents_the_installation_is_told_and_the_checks_can_be_repeated()
    {
        RequirePackage();
        // The folder of the installation that is already here.
        var taken = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20], a => a with { InstallDirectory = installation.Context.Answers.InstallDirectory });
        WizardTests.OnWindowsThread(() =>
        {
            using var form = NewForm(taken);
            Choose(form, "Nuova installazione");
            form.Fill(taken.Answers);
            foreach (var _ in Enumerable.Range(0, 4))
            {
                Press(form, "Avanti");
            }

            WaitFor(form, () => Has(form, "Riprova"));
            Assert.True(Reads(form, "Ci sono punti da risolvere"), Texts(form));
            Assert.Contains(taken.Answers.InstallDirectory, Texts(form), StringComparison.Ordinal);
            Press(form, "Riprova");
            WaitFor(form, () => Has(form, "Riprova"));
            Assert.Equal(taken.Answers.ToJson(), form.Answers().ToJson());
            Assert.False(Directory.Exists(taken.Answers.DataDirectory));
        });
    }

    [Fact]
    public async Task The_trial_of_the_connection_says_what_it_finds()
    {
        RequirePackage();
        var here = installation.Context;
        var nowhere = here.With(here.Answers with { Database = "TI_Test_nessuno" }, here.Payload);
        Assert.Equal((true, true), ((await SqlTrial.RunAsync(here, mustExist: true, Token)).Works, (await SqlTrial.RunAsync(nowhere, mustExist: false, Token)).Works));
        var (works, text) = await SqlTrial.RunAsync(nowhere, mustExist: true, Token);
        Assert.False(works);
        Assert.Contains("non risulta", text, StringComparison.Ordinal);
        Assert.Equal(0, await Installation.SqlAsync<int>("master", "SELECT COUNT(*) FROM sys.databases WHERE name = N'TI_Test_nessuno'"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void RequirePackage() => Assert.SkipWhen(Installation.Package is null, "TI_PACKAGE is not set.");

    private static WizardForm NewForm(SetupContext context)
    {
        var form = new WizardForm(context.Payload) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000) };
        form.Show();
        return form;
    }

    private static void Choose(Form form, string title)
    {
        WizardTests.Descendants(form).OfType<RadioButton>().Single(b => b.Text == title).Checked = true;
        System.Windows.Forms.Application.DoEvents();
    }

    private static void Press(Form form, string text)
    {
        var button = WizardTests.Descendants(form).OfType<Button>().SingleOrDefault(b => b.Text == text && b is { Visible: true, Enabled: true });
        Assert.True(button is not null, $"There is no button {text} to press: {Texts(form)}");
        button.PerformClick();
        System.Windows.Forms.Application.DoEvents();
    }

    private static bool Has(Form form, string button) => WizardTests.Descendants(form).OfType<Button>().Any(b => b.Text == button && b is { Visible: true, Enabled: true });

    private static bool Reads(Form form, string text) => WizardTests.Descendants(form).OfType<Label>().Any(l => l.Visible && l.Text == text);

    private static string Texts(Form form) => string.Join(" | ", WizardTests.Descendants(form).OfType<Label>().Where(l => l.Visible).Select(l => l.Text));

    private static void WaitFor(Form form, Func<bool> condition)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(limit.Elapsed < Patience, $"It has not happened: {Texts(form)}");
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(20);
        }
    }
}
