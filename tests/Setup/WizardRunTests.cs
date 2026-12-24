using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
                var form = NewWindow(other);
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
                var database = WizardTests.All<TextBox>(form).Single(b => WizardTests.NameOf(b) == "Database");
                database.Text += "x";
                WizardTests.Pump();
                Assert.DoesNotContain("Connesso", WizardTests.Texts(form), StringComparison.Ordinal); // It was about another database.
                database.Text = other.Answers.Database;
                Press(form, "Avanti");
                WaitFor(form, () => Has(form, "Installa"));
                Assert.False(Directory.Exists(other.Answers.InstallDirectory)); // Up to here it has only looked.
                Assert.DoesNotContain(WizardTests.All<Button>(form), b => b.IsDefault); // Enter pressed once too often does not install.

                Press(form, "Installa");
                WaitFor(form, () => WizardTests.Texts(form).Contains("passi completati su", StringComparison.Ordinal));
                WizardTests.Save(form, "avanzamento");
                WaitFor(form, () => Has(form, "Torna all'inizio"));
                WizardTests.Save(form, "fatto");
                Assert.True(Reads(form, "Fatto"), WizardTests.Texts(form));
                Assert.True(Has(form, "Apri il sito"));
                Assert.True(new SetupJournal(other.JournalPath).IsComplete);

                // It finds by itself what it has just installed, also where it is not in the usual folder.
                Press(form, "Torna all'inizio");
                Choose(form, "Verifica");
                Press(form, "Avanti");
                WaitFor(form, () => Has(form, "Torna all'inizio"));
                Assert.True(Reads(form, "Tutto funziona"), WizardTests.Texts(form));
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
            var form = NewWindow(taken);
            Choose(form, "Nuova installazione");
            form.Fill(taken.Answers);
            foreach (var _ in Enumerable.Range(0, 4))
            {
                Press(form, "Avanti");
            }

            WaitFor(form, () => Has(form, "Riprova"));
            Assert.True(Reads(form, "Ci sono punti da risolvere"), WizardTests.Texts(form));
            Assert.Contains(taken.Answers.InstallDirectory, WizardTests.Texts(form), StringComparison.Ordinal);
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

    private static WizardWindow NewWindow(SetupContext context) => WizardTests.Open(new WizardWindow(context.Payload));

    private static void Choose(WizardWindow form, string title)
    {
        form.Select(title);
        WizardTests.Pump();
    }

    private static void Press(Window form, string text)
    {
        var button = WizardTests.All<Button>(form).SingleOrDefault(b => WizardTests.NameOf(b) == text && b is { IsVisible: true, IsEnabled: true, Tag: null });
        Assert.True(button is not null, $"There is no button {text} to press: {WizardTests.Texts(form)}");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WizardTests.Pump();
    }

    private static bool Has(Window form, string button) => WizardTests.All<Button>(form).Any(b => WizardTests.NameOf(b) == button && b is { IsVisible: true, IsEnabled: true });

    private static bool Reads(Window form, string text) => WizardTests.Texts(form).Split(" | ").Contains(text);

    private static void WaitFor(Window form, Func<bool> condition)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(limit.Elapsed < Patience, $"It has not happened: {WizardTests.Texts(form)}");
            WizardTests.Pump();
            Thread.Sleep(20);
        }
    }
}
