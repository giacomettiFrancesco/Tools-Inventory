using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.SqlClient;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Wizard;

/// <summary>
/// The guided procedure: what to do, data, checks, result. It only collects answers and shows progress; the work is done by
/// the same commands as the silent mode.
/// </summary>
public sealed partial class WizardWindow : Window
{
    private readonly Payload? _payload;
    private readonly Shell _shell = new();
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _close;
    private readonly Button _details;
    private readonly Button _copy;
    private readonly Button _openSite;

    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly ComboBox _certificates = new ComboBox().Styled("Ti.ComboBox");
    private readonly CheckBox _untrustedSql = DataPage.NewBox("Accetto un certificato di SQL Server non verificato (sconsigliato, resta segnalato)");
    private readonly CheckBox _unencryptedMail = DataPage.NewBox("Accetto un server di posta senza cifratura (sconsigliato, resta segnalato)");
    private readonly CheckBox _serverLost = DataPage.NewBox("Il server attivo è spento o perso");
    private readonly CheckBox _backupDone = DataPage.NewBox("Una copia di oggi del database esiste già");
    private readonly TextBox _folder = DataPage.NewText(Empty.DataDirectory);
    private readonly TextBlock _signInText = Theme.Text("");

    /// <summary>What can be done on this server, and the list that shows it.</summary>
    private IReadOnlyList<Choice> _offered = [];
    private ChoiceList? _choices;
    private readonly StackPanel _choicePage = new();
    private readonly ScrollViewer _choiceView;

    /// <summary>What must be said before asking for anything.</summary>
    private string _warning = "";

    /// <summary>The pages with values to write, and what each of them asks.</summary>
    private readonly Dictionary<Page, DataPage> _pages;
    private readonly Dictionary<Page, ScrollViewer> _views;

    /// <summary>What the engine does: how far it is, what counts, the steps.</summary>
    private readonly RunView _run = new();

    /// <summary>Those of the environment variables, as in the silent mode.</summary>
    private readonly SqlPasswords _fromEnvironment = ReadEnvironment();

    /// <summary>Forgotten when the window closes.</summary>
    private SqlPasswords _passwords;

    /// <summary>What has been chosen, or null before.</summary>
    private Choice? _choice;

    /// <summary>The database whose values are shown: the user is checking them. Null before they are read.</summary>
    private SetupAnswers? _proposed;

    /// <summary>What the window does not show (ports, addresses, names) stays as it is in the installation.</summary>
    private SetupAnswers? _loaded;

    /// <summary>The folder in which an installation has been looked for, and whether there is one.</summary>
    private (string Folder, bool IsInstalled) _found = ("", false);
    private Page _page;
    private bool _busy;

    /// <summary>The question that waits for an answer, or null.</summary>
    private DialogCard? _question;

    /// <summary>The checks have passed: the command can run.</summary>
    private bool _ready;

    /// <summary>The command has ended, well or badly.</summary>
    private bool _isOver;

    /// <summary>The answer about the download, asked with every plan.</summary>
    private bool _download;

    public WizardWindow(Payload? payload)
    {
        _payload = payload;
        _passwords = _fromEnvironment.Copy();
        Theme.Apply(Resources);
        Title = "Installazione di Tools Inventory";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using (var icon = typeof(WizardWindow).Assembly.GetManifestResourceStream("setup.ico")!)
        {
            Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        _back = Theme.Button("Indietro", GoBack);
        _next = Theme.Button("Avanti", async () => await NextAsync(), "Ti.Button.Primary");
        _close = Theme.Button("Chiudi", Close);
        _details = Theme.Button("Mostra dettagli", ToggleDetails, "Ti.Button.Quiet", Glyph.Details);
        _copy = Theme.Button("Copia", CopyDetails, "Ti.Button.Quiet", Glyph.Copy);
        _openSite = Theme.Button("Apri il sito", OpenSite, "Ti.Button.Primary", Glyph.Open);
        _pages = BuildPages();
        _views = _pages.ToDictionary(p => p.Key, p => Shell.Scrolling(p.Value));
        _choiceView = Shell.Scrolling(_choicePage);
        _run.AddOption(_serverLost);
        _run.AddOption(_backupDone);
        _serverLost.Click += async (_, _) => await RunAsync(plan: true);
        _backupDone.Click += async (_, _) => await RunAsync(plan: true);
        _folder.LostFocus += (_, _) => FillChoices();
        _shell.Attach(this);
        LoadCertificates(null);
        ShowSqlSignIn();
        FillChoices();
        Show(Page.Choice);
    }

    internal enum Page
    {
        Choice,
        Site,
        Accounts,
        Database,
        Checks,
        Result,
    }

    public static int RunGuided()
    {
        var thread = new Thread(() =>
        {
            FreeConsole();
            new System.Windows.Application().Run(new WizardWindow(Payload.Embedded()));
        });
        thread.SetApartmentState(ApartmentState.STA); // Required by the windows of Windows.
        thread.Start();
        thread.Join();
        return 0;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_question is not null)
        {
            _question.GiveUp(); // First the question: who has asked it is waiting.
            e.Cancel = true;
        }

        e.Cancel |= _busy; // Closing in the middle would leave the server half installed.
        base.OnClosing(e);
    }

    /// <param name="Command">As in the silent mode.</param>
    /// <param name="Title">What it does, in a few words.</param>
    /// <param name="Description">When it is needed.</param>
    /// <param name="Editable">Fields that can be changed. Null for all of them, none when there is nothing to ask.</param>
    /// <param name="TestCopy">Option of the command.</param>
    public sealed record Choice(string Command, string Title, string Description, IReadOnlyList<string>? Editable, bool TestCopy = false)
    {
        /// <summary>Written on the button that starts it.</summary>
        public string Action => Command switch
        {
            "install" => "Installa",
            "attach" => TestCopy ? "Crea" : "Collega",
            "update" => "Aggiorna",
            "activate" => "Attiva",
            "configure" => "Applica",
            "move-database" => "Sposta",
            PasswordsCommand => "Cambia",
            _ => "Esegui",
        };

        internal string Glyph => Command switch
        {
            "install" => Wizard.Glyph.Install,
            "attach" => TestCopy ? Wizard.Glyph.Trial : Wizard.Glyph.Connect,
            "update" => Wizard.Glyph.Update,
            "activate" => Wizard.Glyph.Activate,
            "configure" => Wizard.Glyph.Repair,
            "move-database" => Wizard.Glyph.Move,
            PasswordsCommand => Wizard.Glyph.Password,
            "rollback" => Wizard.Glyph.Back,
            "uninstall" => Wizard.Glyph.Remove,
            _ => Wizard.Glyph.Verify,
        };
    }

    private const string PasswordsCommand = "sql-passwords";

    private static readonly Choice[] ForNewServer =
    [
        new("install", "Nuova installazione", "Prima installazione, con un database nuovo.", null),
        new("attach", "Collega a un'installazione esistente", "Server nuovo o ricostruito. Bastano istanza SQL e database: quello in uso continua a lavorare fino all'attivazione.", null),
        new("attach", "Crea un ambiente di prova", "Da una copia ripristinata del database. Le mail restano spente e l'originale non viene toccato.", null, TestCopy: true),
    ];

    private static readonly Choice[] ForInstalledServer =
    [
        new("update", "Aggiorna", "Passa alla versione di questo pacchetto. Gli utenti vedono la manutenzione per qualche minuto.", []),
        new("activate", "Attiva questo server", "Da quel momento scrive solo questo; l'altro si ferma.", []),
        new("configure", "Modifica o ripara", "Certificato, gruppi, porte. Rimette a posto anche ciò che è stato alterato.",
            ["siteHost", "certificateThumbprint", "administratorsGroup", "secretsGroup", "allowUntrustedSqlCertificate", "allowUnencryptedMail"]),
        new("move-database", "Sposta il database", "Su un'altra istanza SQL o con un altro nome. Quello di prima resta intatto, ma ritirato.",
            ["sqlServer", "database", "backupDirectory", "allowUntrustedSqlCertificate"]),
        new(PasswordsCommand, "Cambia le password di SQL Server", "Quelle con cui il sito e i processi entrano nel database: Setup ne fa di nuove. Il sito resta fermo per qualche secondo.", []),
        new("rollback", "Torna indietro", "Alla versione precedente, oppure annulla un intervento che si è interrotto.", []),
        new("verify", "Verifica", "Controlla tutto e scrive il rapporto. Non modifica nulla.", []),
        new("uninstall", "Rimuovi", "Toglie tutto da questo server. Il database non viene toccato.", []),
    ];

    /// <summary>What can be done on this server, according to its journal.</summary>
    public static IReadOnlyList<Choice> ChoicesFor(SetupJournal journal, string? version)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return !journal.IsComplete ? ForNewServer
            : journal.Change is not null ? [.. ForInstalledServer.Where(c => c.Command is "rollback" or "uninstall")]
            : [.. ForInstalledServer.Where(c => (c.Command != "update" || (version is not null && journal.Version is not null && Payload.Number(version) > Payload.Number(journal.Version)))
                && (c.Command != "rollback" || journal.Previous.Count > 0) && (c.Command != PasswordsCommand || journal.Recorded?.UseSqlLogins == true))];
    }

    private static SetupAnswers Empty { get; } = new()
    {
        SiteHost = "",
        CertificateThumbprint = "",
        WebAccount = "",
        JobsAccount = "",
        AdministratorsGroup = "",
        SqlServer = "",
    };

    /// <summary>What the user has typed, in the same form as the answers file.</summary>
    public SetupAnswers Answers() => (_loaded ?? Empty) with
    {
        SiteHost = _fields["siteHost"].Text.Trim(),
        CertificateThumbprint = (_certificates.SelectedItem as CertificateChoice)?.Thumbprint ?? "",
        WebAccount = _fields["webAccount"].Text.Trim(),
        JobsAccount = _fields["jobsAccount"].Text.Trim(),
        AdministratorsGroup = _fields["administratorsGroup"].Text.Trim(),
        SqlServer = _fields["sqlServer"].Text.Trim(),
        Database = _fields["database"].Text.Trim(),
        InstallDirectory = _fields["installDirectory"].Text.Trim(),
        DataDirectory = _fields["dataDirectory"].Text.Trim(),
        AllowUntrustedSqlCertificate = _untrustedSql.IsChecked == true,
        AllowUnencryptedMail = _unencryptedMail.IsChecked == true,
        SecretsGroup = _fields["secretsGroup"].Text.Trim() is { Length: > 0 } group ? group : null,
        BackupDirectory = _fields["backupDirectory"].Text.Trim() is { Length: > 0 } folder ? folder : null,
        UseSqlLogins = _signIn.UseSqlLogins,
        SqlWebLogin = _signIn.SqlWebLogin,
        SqlJobsLogin = _signIn.SqlJobsLogin,
        SqlSetupLogin = _signIn.SqlSetupLogin,
    };

    /// <summary>What has been chosen about the logins of SQL Server. The other fields of these answers are not looked at.</summary>
    private SetupAnswers _signIn = Empty;

    public void Fill(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        _loaded = _signIn = answers;
        ShowSqlSignIn();
        _fields["siteHost"].Text = answers.SiteHost;
        _fields["webAccount"].Text = answers.WebAccount;
        _fields["jobsAccount"].Text = answers.JobsAccount;
        _fields["administratorsGroup"].Text = answers.AdministratorsGroup;
        _fields["sqlServer"].Text = answers.SqlServer;
        _fields["database"].Text = answers.Database;
        _fields["installDirectory"].Text = answers.InstallDirectory;
        _fields["dataDirectory"].Text = answers.DataDirectory;
        _untrustedSql.IsChecked = answers.AllowUntrustedSqlCertificate;
        _unencryptedMail.IsChecked = answers.AllowUnencryptedMail;
        _fields["secretsGroup"].Text = answers.SecretsGroup ?? "";
        _fields["backupDirectory"].Text = answers.BackupDirectory ?? "";
        LoadCertificates(answers.CertificateThumbprint);
        foreach (var page in _pages.Values)
        {
            foreach (var row in page.Rows)
            {
                row.Mark(null);
            }

            page.IsOpen |= HasUnusualValues(page);
            page.Arrange();
        }
    }

    /// <summary>What is not as proposed must be seen, also where it is rarely needed.</summary>
    private bool HasUnusualValues(DataPage page)
    {
        var answers = Answers();
        return page.Rows.Any(r => r.Key switch
        {
            "installDirectory" => answers.InstallDirectory != Empty.InstallDirectory,
            "dataDirectory" => answers.DataDirectory != Empty.DataDirectory,
            "backupDirectory" => answers.BackupDirectory is not null,
            "allowUntrustedSqlCertificate" => answers.AllowUntrustedSqlCertificate,
            "allowUnencryptedMail" => answers.AllowUnencryptedMail,
            _ => false,
        });
    }

    private const string CertificateKey = "certificateThumbprint";
    private const string TrialKey = "trial";

    private Dictionary<Page, DataPage> BuildPages()
    {
        var trial = Theme.Button("Prova connessione", async () => await TryDatabaseAsync(), "Ti.Button.Small");
        trial.HorizontalAlignment = HorizontalAlignment.Left;
        var pages = new Dictionary<Page, DataPage>
        {
            [Page.Site] = new([
                NewText("siteHost", "Nome del sito", "", "Per esempio strumenti.azienda.local, non il nome del server."),
                new FieldRow(CertificateKey, "Certificato del sito", _certificates, "Per quel nome, con la chiave privata. Importa lo carica da un file PFX.", Theme.Button("Importa...", ImportCertificate, "Ti.Button.Small")),
                NewText("installDirectory", "Cartella del programma", Empty.InstallDirectory, "", isAdvanced: true),
                NewText("dataDirectory", "Cartella delle impostazioni", Empty.DataDirectory, "", isAdvanced: true),
                new FieldRow("allowUnencryptedMail", "Posta", _unencryptedMail, "", isAdvanced: true),
            ]),
            [Page.Accounts] = new([
                NewText("webAccount", "Account del sito", "", @"Un gMSA, scritto DOMINIO\nome$."),
                NewText("jobsAccount", "Account dei processi", "", "Un gMSA, diverso da quello del sito."),
                NewText("administratorsGroup", "Gruppo degli amministratori", "", @"DOMINIO\gruppo. Chi ne fa parte apre il pannello di amministrazione."),
                NewText("secretsGroup", "Gruppo dei due account", "", "Facoltativo. Serve solo se il server di posta chiede una password."),
            ]),
            [Page.Database] = new([
                NewText("sqlServer", "Istanza SQL Server", "", @"server,porta oppure server\istanza."),
                NewText("database", "Database", Empty.Database, ""),
                new FieldRow(FieldProblems.SignIn, "Accesso a SQL Server", _signInText, "", Theme.Button("Cambia...", ChooseSqlSignIn, "Ti.Button.Small")),
                new FieldRow(TrialKey, "Prova", trial, "Non modifica nulla."),
                NewText("backupDirectory", "Cartella per le copie", "", "Facoltativa, come la vede SQL Server. Serve per aggiornare o spostare il database.", isAdvanced: true),
                new FieldRow("allowUntrustedSqlCertificate", "Certificato di SQL Server", _untrustedSql, "", isAdvanced: true),
            ]),
        };
        foreach (var row in pages.Values.SelectMany(p => p.Rows))
        {
            switch (row.Input)
            {
                case TextBox box:
                    box.TextChanged += (_, _) => Forget(row);
                    box.LostFocus += (_, _) => Check(row, box.Text);
                    break;
                case ComboBox list:
                    list.SelectionChanged += (_, _) => Forget(row);
                    break;
                case CheckBox box:
                    box.Checked += (_, _) => Forget(row);
                    box.Unchecked += (_, _) => Forget(row);
                    break;
            }
        }

        return pages;

        // What was said was about other values.
        void Forget(FieldRow row)
        {
            row.Mark(null);
            pages[Page.Database][TrialKey].Mark(null);
        }

        void Check(FieldRow row, string text)
        {
            if (text.Trim().Length > 0) // One still empty is not wrong yet.
            {
                row.Mark(FieldProblems.Of(Answers()).FirstOrDefault(p => p.Keys is [var only] && only == row.Key).Text);
            }
        }

        FieldRow NewText(string key, string label, string value, string hint, bool isAdvanced = false)
        {
            var box = DataPage.NewText(value);
            _fields[key] = box;
            return new FieldRow(key, label, box, hint, isAdvanced: isAdvanced);
        }
    }

    private void FillChoices()
    {
        var folder = _folder.Text.Trim();
        IReadOnlyList<Choice> choices = ForNewServer;
        SetupAnswers? recorded = null;
        _warning = "";
        try
        {
            var journal = new SetupJournal(new SetupContext(Empty with { DataDirectory = folder }, Payload.Named("0")).JournalPath);
            choices = ChoicesFor(journal, _payload?.Version);
            recorded = journal.IsComplete ? journal.Recorded : null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _warning = error.Message;
        }

        if (recorded is not null || folder != _found.Folder)
        {
            _loaded = recorded; // Otherwise what has been read from a database stays, also what the window does not show.
        }

        _found = (folder, recorded is not null);
        if (!_offered.SequenceEqual(choices))
        {
            _offered = choices;
            _choices = new ChoiceList([.. choices.Select(c => (c.Glyph, c.Title, c.Description))], UpdateButtons);
        }

        ArrangeChoices();
        UpdateButtons();
    }

    private void ArrangeChoices()
    {
        var warning = _payload is null ? Program.NoPackage
            : !PrerequisitesStep.IsAdministrator ? "Setup non ha i diritti per lavorare su questo server. Chiudi, poi aprilo di nuovo con Esegui come amministratore."
            : _warning;
        if (_choicePage.Children.Count == 0)
        {
            _choicePage.Children.Add(new ContentControl { Focusable = false });
            _choicePage.Children.Add(new ContentControl { Focusable = false });
            _choicePage.Children.Add(Theme.Rule(new Thickness(0, 14, 0, 0)));
            _choicePage.Children.Add(new FieldRow("folder", "Cartella delle impostazioni", _folder.Named("Cartella delle impostazioni di questo server"), "Di questo server. Si cambia di rado."));
        }

        ((ContentControl)_choicePage.Children[0]).Content = warning.Length > 0 ? new Callout(warning, Tone.Warning) { Margin = new Thickness(0, 0, 0, 16) } : null;
        ((ContentControl)_choicePage.Children[1]).Content = _choices;
        _choicePage.Children[2].Visibility = _choices is { AreCards: true } ? Visibility.Visible : Visibility.Collapsed; // Rows already end with a line.
    }

    /// <summary>The pages of a command, in order. To connect to an installation the database comes first: it knows the rest.</summary>
    internal static IReadOnlyList<Page> PagesOf(Choice? choice) => choice switch
    {
        null => [Page.Choice],
        { Command: "attach" } => [Page.Choice, Page.Database, Page.Site, Page.Accounts, Page.Checks, Page.Result],
        { Command: "verify" or "uninstall" } => [Page.Choice, Page.Result],
        { Editable: [] } => [Page.Choice, Page.Checks, Page.Result],
        { Command: "move-database" } => [Page.Choice, Page.Database, Page.Checks, Page.Result],
        _ => [Page.Choice, Page.Site, Page.Accounts, Page.Database, Page.Checks, Page.Result],
    };

    private void Show(Page page)
    {
        _page = page;
        _isOver = false;
        const string check = "Controlla i valori e correggi ciò che su questo server è diverso.";
        var (title, hint) = page switch
        {
            Page.Choice => ("Che cosa vuoi fare?", "Prima di modificare qualcosa vedrai sempre l'elenco di ciò che cambia."),
            Page.Site => ("Il sito", _choice!.Command == "install" ? "Il nome DNS e il certificato devono già esistere." : check),
            Page.Accounts => ("Account e gruppi", _choice!.Command == "install" ? "Devono già esistere in Active Directory: Setup non li crea e non li modifica." : check),
            Page.Database when _choice is { Command: "attach" } => ("Il database dell'installazione", "Gli altri valori vengono letti da lì: poi li controlli."),
            Page.Database when _choice is { Command: "move-database" } => ("Dove spostare il database", _choice.Description),
            Page.Database when _choice is { Command: "configure" } => ("Il database", $"In uso: {_loaded?.Database} su {_loaded?.SqlServer}. Per cambiarlo scegli Sposta il database."),
            Page.Database => ("Il database", "Lo crea Setup, oppure lo prepara prima chi gestisce SQL Server."),
            Page.Checks => ("Riepilogo", "Controllo in corso: non viene modificato nulla."),
            _ => (_choice!.Title, _choice.Command == "verify" ? "Controllo in corso: non viene modificato nulla." : "In corso. Non spegnere il server."),
        };
        _shell.SetTitle(title, hint);
        _shell.Body = page switch { Page.Choice => _choiceView, Page.Checks or Page.Result => _run, _ => _views[page] };
        _serverLost.Visibility = Shown(page == Page.Checks && _choice?.Command == "activate");
        _backupDone.Visibility = Shown(page == Page.Checks && _choice?.Command is "activate" or "update");
        _run.ShowDetails(false);
        ShowRail();
        ShowButtons(canOpenSite: false);
        _shell.UpdateLayout();
        var start = page switch
        {
            Page.Choice => (FrameworkElement?)_choices?.Current ?? _folder,
            Page.Checks or Page.Result => _back,
            _ => _pages[page].Rows.FirstOrDefault(r => r.IsOffered && r.Input is TextBox or ComboBox)?.Input ?? (FrameworkElement)_next,
        };
        start.Focus();
        (start as TextBox)?.SelectAll(); // As everywhere in Windows: what is typed takes the place of what is there.
    }

    private static Visibility Shown(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private void ShowRail()
    {
        // Before the choice is confirmed the way ahead is already that of what is selected.
        var pages = PagesOf(_choice ?? Selected).ToList();
        var names = pages.Select(p => p switch
        {
            Page.Choice => "Operazione",
            Page.Site => "Sito",
            Page.Accounts => "Account",
            Page.Database => "Database",
            Page.Checks => "Riepilogo",
            _ => "Esito",
        }).ToList();
        _shell.SetRail(_payload?.Version, Environment.MachineName, names, pages.IndexOf(_page), _isOver);
    }

    /// <summary>Puts the buttons of a page in their place.</summary>
    private void ShowButtons(bool canOpenSite)
    {
        var isRun = _page is Page.Checks or Page.Result;
        Theme.SetText(_details, _run.AreDetailsShown ? "Nascondi dettagli" : "Mostra dettagli", Glyph.Details);
        Theme.SetText(_back, _page == Page.Result ? "Torna all'inizio" : "Indietro");
        _shell.SetButtons(
            !isRun ? [] : _run.AreDetailsShown ? [_details, _copy] : [_details],
            _page switch
            {
                Page.Choice => [_close, _next],
                Page.Result => canOpenSite ? [_close, _back, _openSite] : [_close, _back],
                _ => [_close, _back, _next],
            });
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        Theme.SetText(_next, _page != Page.Checks ? "Avanti" : _ready ? _choice!.Action : "Riprova");
        _next.IsEnabled = !_busy && (_page != Page.Choice || Selected is not null);
        _back.IsEnabled = _close.IsEnabled = _serverLost.IsEnabled = _backupDone.IsEnabled = !_busy;
        // Nothing that changes the server can start with a key pressed once too often.
        _next.IsDefault = _page is not (Page.Checks or Page.Result);
        if (_page == Page.Choice)
        {
            ShowRail();
        }
    }

    private Choice? Selected => _choices is { Selected: >= 0 and var index } ? _offered[index] : null;

    /// <summary>What the command cannot change is not asked.</summary>
    private void Restrict()
    {
        foreach (var page in _pages.Values)
        {
            foreach (var row in page.Rows)
            {
                row.IsOffered = _choice?.Editable is not { } editable || row.Key is FieldProblems.SignIn or TrialKey || editable.Contains(row.Key);
            }

            page.IsOpen = HasUnusualValues(page) || !page.Rows.Any(r => r is { IsOffered: true, IsAdvanced: false, Input: TextBox or ComboBox });
            page.Arrange();
        }
    }

    private void GoBack()
    {
        if (_page == Page.Result)
        {
            // Other things can be done now, also after a failure.
            _folder.Text = Answers().DataDirectory;
            _found = (_folder.Text, false);
            _choice = null;
            FillChoices();
            Show(Page.Choice);
            return;
        }

        var pages = PagesOf(_choice).ToList();
        var before = pages[pages.IndexOf(_page) - 1];
        if (before == Page.Choice)
        {
            _choice = null;
        }

        Show(before);
    }

    private async Task NextAsync()
    {
        if (_payload is null)
        {
            return; // The page already says why.
        }

        switch (_page)
        {
            case Page.Choice when Selected is { } selected:
                Choose(selected);
                if (selected.Command == "uninstall"
                    && !Ask(new MessageDialog($"Rimuovere {_loaded!.SiteName} da questo server?", "Il database non viene toccato.", Tone.Warning, "Rimuovi", "Annulla", startsOnNo: true, takesAway: true)))
                {
                    _choice = null;
                    return;
                }

                await GoOnAsync();
                return;
            case Page.Checks:
                await RunAsync(plan: !_ready);
                return;
            case Page.Site or Page.Accounts or Page.Database:
                if (MarkProblems(_page) || (_page == Page.Database && _choice is { Command: "attach" } && !await ProposeAsync()))
                {
                    return;
                }

                await GoOnAsync();
                return;
        }
    }

    /// <summary>To the page after this one. The last ones start the command by themselves.</summary>
    private async Task GoOnAsync()
    {
        var pages = PagesOf(_choice).ToList();
        var next = pages[pages.IndexOf(_page) + 1];
        if (_pages.ContainsKey(next))
        {
            Show(next);
        }
        else if (_choice!.Editable is [] || !HasProblems())
        {
            await RunAsync(plan: next == Page.Checks);
        }
    }

    /// <summary>Marks the wrong values of a page and goes to the first one. False if there is none.</summary>
    private bool MarkProblems(Page page)
    {
        FieldRow? first = null;
        var problems = FieldProblems.Of(Answers());
        foreach (var row in _pages[page].Rows.Where(r => r.IsOffered && r.Key != TrialKey))
        {
            var problem = problems.FirstOrDefault(p => p.Keys.Contains(row.Key)).Text;
            row.Mark(problem);
            first ??= problem is null ? null : row;
        }

        if (first is null)
        {
            return false;
        }

        if (first.IsAdvanced)
        {
            _pages[page].IsOpen = true;
            _pages[page].Arrange();
        }

        _shell.UpdateLayout();
        first.Input.Focus();
        first.BringIntoView();
        return true;
    }

    /// <summary>Goes to the first page with a wrong value: some are seen only when all of them are there.</summary>
    private bool HasProblems()
    {
        var problems = FieldProblems.Of(Answers());
        foreach (var page in PagesOf(_choice).Where(_pages.ContainsKey))
        {
            if (_pages[page].Rows.Where(r => r.IsOffered).Select(r => r.Key).Intersect(problems.SelectMany(p => p.Keys)).Any())
            {
                Show(page);
                return MarkProblems(page);
            }
        }

        if (problems.Count > 0)
        {
            Warn("Alcuni valori non vanno bene", string.Join(Environment.NewLine, Answers().Problems().Prepend("Sono dell'installazione e da qui non si cambiano:")));
        }

        return problems.Count > 0;
    }

    /// <summary>Goes to the data of a command, as if it had been chosen.</summary>
    public void Open(Choice choice)
    {
        Choose(choice);
        Show(PagesOf(choice)[1]);
    }

    /// <summary>For the tests: a page of the command chosen, and what it asks.</summary>
    internal IReadOnlyList<FieldRow> OpenPage(Page page)
    {
        Show(page);
        if (!_pages.TryGetValue(page, out var data))
        {
            return [];
        }

        data.IsOpen = true;
        data.Arrange();
        return [.. data.Rows.Where(r => r.IsOffered)];
    }

    internal bool MarkProblemsOf(Page page) => MarkProblems(page);

    /// <summary>For the tests: as a click on what can be done.</summary>
    internal void Select(string title) => _choices!.Selected = _offered.ToList().FindIndex(c => c.Title == title);

    private void Choose(Choice choice)
    {
        (_choice, _proposed, _ready) = (choice, null, false);
        (_serverLost.IsChecked, _backupDone.IsChecked) = (false, false);
        _passwords = _fromEnvironment.Copy(); // What has been typed is asked again: it may have been wrong.
        if (_found.IsInstalled)
        {
            Fill(_loaded!); // On a new server what has already been typed stays.
        }

        Restrict();
    }

    /// <summary>Reads the installation from its database: the user only confirms. False if it cannot be read.</summary>
    private async Task<bool> ProposeAsync()
    {
        var typed = Answers();
        if (_proposed is not null && _proposed.Sql == typed.Sql)
        {
            return true; // Already read, and perhaps corrected since.
        }

        var trial = _pages[Page.Database][TrialKey];
        var fields = new JsonObject
        {
            ["sqlServer"] = typed.SqlServer,
            ["database"] = typed.Database,
            ["allowUntrustedSqlCertificate"] = typed.AllowUntrustedSqlCertificate,
        };
        foreach (var (name, value) in new[] { ("sqlSetupLogin", typed.SqlSetupLogin), ("sqlWebLogin", typed.SqlWebLogin), ("sqlJobsLogin", typed.SqlJobsLogin), ("backupDirectory", typed.BackupDirectory) })
        {
            if (!string.IsNullOrEmpty(value))
            {
                fields[name] = value;
            }
        }

        if (typed.UseSqlLogins)
        {
            fields["useSqlLogins"] = true; // Otherwise as the installation does.
        }

        if (!Complete("verify", typed))
        {
            return false;
        }

        SetBusy(true);
        try
        {
            trial.Tell("Lettura dell'installazione in corso...", null);
            var read = await Task.Run(() => SetupRequest.OfDatabaseAsync(fields, CancellationToken.None, _passwords));
            Fill(read);
            _proposed = Answers();
            return true;
        }
        catch (JsonException)
        {
            // An installation that has not written its values: the user fills them in.
            trial.Mark(null);
            _proposed = typed;
            return true;
        }
        catch (SqlException error)
        {
            trial.Tell(SqlTrial.Explain(error), Tone.Danger);
            _passwords = _fromEnvironment.Copy(); // It may have been a wrong password: it is asked again.
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            trial.Tell(error.Message, Tone.Danger);
        }
        finally
        {
            SetBusy(false);
        }

        return false;
    }

    private async Task TryDatabaseAsync()
    {
        // Wrong values never reach SQL Server, and a password never travels where somebody could read it.
        var typed = Answers();
        if (_busy || _payload is null || MarkProblems(Page.Database) || !Complete("verify", typed))
        {
            return;
        }

        var trial = _pages[Page.Database][TrialKey];
        trial.Tell("Connessione in corso...", null);
        SetBusy(true);
        try
        {
            var context = new SetupContext(typed, _payload) { Passwords = _passwords };
            var (works, text) = await Task.Run(() => SqlTrial.RunAsync(context, mustExist: _choice?.Command is "attach" or "configure", CancellationToken.None));
            trial.Tell(text, works ? Tone.Good : Tone.Danger);
            if (!works)
            {
                _passwords = _fromEnvironment.Copy(); // It may have been a wrong password: it is asked again.
            }
        }
        finally
        {
            SetBusy(false);
            trial.Input.Focus();
        }
    }

    private bool MayDownload() => Ask(new MessageDialog(
        "Manca un componente di Microsoft",
        string.Join(
            Environment.NewLine,
            "Il sito ha bisogno di ASP.NET Core Hosting Bundle, che su questo server non c'è.",
            $"Vuoi che Setup lo scarichi da {HostingBundleDownload.Host}? Lo farà solo quando darai il via, dopo averti mostrato il piano.",
            "Altrimenti scaricalo tu da un altro computer e metti il file accanto a Setup."),
        tone: null, "Scarica", "Non scaricare"));

    private async Task RunAsync(bool plan)
    {
        var choice = _choice!;
        if (!Complete(choice.Command, Answers()))
        {
            return;
        }

        if (plan)
        {
            using var bundle = new HostingBundleStep();
            _download = choice.Command is "install" or "attach" && bundle.IsMissing && MayDownload();
        }

        // Only a new installation does exactly what the plan says, one line for each step. After one that was interrupted it first cleans.
        var isCounted = !plan && choice.Command is "install" or "attach" && !_run.Steps.Planned.Any(p => p.StartsWith("Rimozione:", StringComparison.Ordinal));
        _ready = false;
        _run.Start(keepPlan: isCounted);
        Show(plan ? Page.Checks : Page.Result);
        SetBusy(true);
        using var log = new LineWriter(line => Dispatcher.BeginInvoke(() => _run.Append(line)));
        var context = new SetupContext(Answers(), _payload!) { Passwords = _passwords };
        var options = new SetupOptions(plan, _serverLost.IsChecked == true, _backupDone.IsChecked == true, choice.TestCopy, _download);
        // Scripts for the administrator of SQL Server go where they are easy to find.
        var scripts = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        try
        {
            if (choice.Command is "verify" or "uninstall")
            {
                var done = await Task.Run(() => Program.ExecuteAsync(choice.Command, context, scripts, log, options)) == 0;
                var (title, hint) = (choice.Command, done) switch
                {
                    ("verify", true) => ("Tutto funziona", $"Il rapporto è in {context.ReportPath}."),
                    ("verify", _) => ("La verifica segnala errori", "Ogni errore indica il rimedio."),
                    (_, true) => ("Rimosso", "Restano il database, il certificato e le funzionalità di Windows."),
                    _ => ("Rimozione non completa", "Risolvi la causa indicata e ripeti."),
                };
                Conclude(done, title, hint);
                return;
            }

            var outcome = await Task.Run(() => Program.RunAsync(choice.Command, context, scripts, log, options));
            if (!plan || outcome == SetupOutcome.AlreadyInstalled)
            {
                if (_page != Page.Result)
                {
                    Show(Page.Result);
                }

                await ReportAsync(context, outcome, log);
                return;
            }

            _ready = outcome == SetupOutcome.Planned;
            _run.Stop(_ready);
            if (_ready)
            {
                _shell.SetTitle("Riepilogo", $"Finora non è stato modificato nulla. Leggi che cosa farà Setup, poi scegli {choice.Action}.");
            }
            else
            {
                _shell.SetTitle("Ci sono punti da risolvere", "Non è stato modificato nulla. Risolvi i punti elencati, poi scegli Riprova. Con Indietro correggi i valori.");
            }
        }
#pragma warning disable CA1031 // Last barrier of the window: the message must reach the user.
        catch (Exception error)
#pragma warning restore CA1031
        {
            _run.Append($"[errore] {error.Message}");
            Conclude(done: false, "Non riuscito", plan ? "Non è stato modificato nulla." : "Setup si è fermato per un motivo imprevisto. Torna all'inizio: vedrai che cosa si può fare.");
        }
        finally
        {
            SetBusy(false);
            _back.Focus();
        }
    }

    private async Task ReportAsync(SetupContext context, SetupOutcome outcome, TextWriter log)
    {
        if (outcome is not (SetupOutcome.Completed or SetupOutcome.AlreadyInstalled))
        {
            Conclude(done: false, "Non riuscito", outcome switch
            {
                SetupOutcome.RolledBack => "Il server è tornato allo stato di partenza.",
                SetupOutcome.ChecksFailed => "Risolvi i punti elencati e riprova. Il server funziona come prima.",
                _ => "Il server non è tornato del tutto allo stato di partenza. Torna all'inizio e riprova: Setup riprenderà da lì.",
            });
            return;
        }

        _shell.SetTitle(_choice!.Title, "Verifica finale in corso.");
        _run.StartVerification();
        var failed = await Task.Run(() => Program.VerifyAsync(Program.InstalledContext(context), log)) != 0;
        var isWaiting = _choice is { Command: "attach", TestCopy: false };
        Conclude(!failed, failed ? "Fatto, ma la verifica segnala errori" : "Fatto", $"Il rapporto è in {context.ReportPath}.", failed ? [] : NextStepsOf(context, isWaiting), canOpenSite: !isWaiting);
    }

    private string[] NextStepsOf(SetupContext context, bool isWaiting) => isWaiting
        ? ["Questo server è in attesa: provalo come amministratore.", "Torna all'inizio e scegli Attiva questo server. Da quel momento scrive solo questo."]
        : _choice!.Command == "install"
        ?
        [
            $"Apri {context.SiteUrl} dal PC di un amministratore.",
            "In Ruoli assegna i gruppi: finché non lo fai entrano solo gli amministratori.",
            "In Posta indica il server. Le mail restano spente finché non le accendi in Regole.",
        ]
        : [$"Apri {context.SiteUrl} dal PC di un utente e controlla che tutto funzioni."];

    private void Conclude(bool done, string title, string hint, string[]? next = null, bool canOpenSite = false)
    {
        _isOver = done;
        _run.Conclude(done, next ?? []);
        _shell.SetTitle(title, hint);
        ShowRail();
        ShowButtons(canOpenSite);
    }

    private void ToggleDetails()
    {
        _run.ShowDetails(!_run.AreDetailsShown);
        ShowButtons(canOpenSite: _openSite.Parent is not null);
        _details.Focus();
    }

    private void CopyDetails()
    {
        try
        {
            Clipboard.SetText(_run.Details);
        }
        catch (ExternalException)
        {
            Warn("Il testo non è stato copiato", "Un altro programma sta usando gli Appunti. Riprova, oppure seleziona il testo e copialo da lì.");
        }
    }

    /// <summary>
    /// Asks the desktop to open it: started from here the browser would have the rights of an administrator, and whatever it opens
    /// would have them too.
    /// </summary>
    private void OpenSite()
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        try
        {
            using var started = Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { new SetupContext(Answers(), _payload!).SiteUrl } });
        }
        catch (Win32Exception error)
        {
            Warn("Il sito non si è aperto", error.Message);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Cursor = busy ? System.Windows.Input.Cursors.AppStarting : null;
        foreach (var page in _pages.Values)
        {
            page.IsEnabled = !busy;
        }

        UpdateButtons();
    }

    private void Warn(string title, string text) => Ask(new MessageDialog(title, text, Tone.Warning));

    /// <summary>Waits for the answer as a window of Windows would do, while this one stays alive. False if the user gives up.</summary>
    private bool Ask(DialogCard card)
    {
        _question = card;
        try
        {
            var asked = _shell.AskAsync(card);
            if (!asked.IsCompleted)
            {
                var frame = new DispatcherFrame();
                asked.ContinueWith(_ => frame.Continue = false, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }

            return asked.GetAwaiter().GetResult();
        }
        finally
        {
            _question = null;
        }
    }

    private void LoadCertificates(string? selected)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        _certificates.Items.Clear();
        foreach (var certificate in store.Certificates.Where(c => c.HasPrivateKey).OrderBy(c => c.Subject, StringComparer.CurrentCultureIgnoreCase))
        {
            var choice = new CertificateChoice(certificate.Thumbprint, $"{certificate.GetNameInfo(X509NameType.DnsName, false)}, scade il {certificate.NotAfter:dd/MM/yyyy}");
            _certificates.Items.Add(choice);
            if (string.Equals(choice.Thumbprint, selected, StringComparison.OrdinalIgnoreCase))
            {
                _certificates.SelectedItem = choice;
            }
        }
    }

    private void ImportCertificate()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Certificato con chiave privata|*.pfx;*.p12", Title = "Importa certificato" };
        var password = new PasswordDialog("Password del certificato", "Serve solo ora e non viene salvata.");
        if (dialog.ShowDialog(this) != true || !Ask(password))
        {
            return;
        }

        try
        {
            // The key cannot be exported again from this server. The password is used here and forgotten.
            using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                dialog.FileName, password.Password, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Add(certificate);
            LoadCertificates(certificate.Thumbprint);
        }
        catch (CryptographicException error)
        {
            Warn("Il certificato non è stato importato", error.Message);
        }
    }

    /// <summary>Asks for the passwords that the command needs and nobody has typed yet. False if the user gives up.</summary>
    private bool Complete(string command, SetupAnswers answers) => _passwords.Complete(command, answers, (login, variable) =>
    {
        // Those of the site and of the jobs are needed also later: the site reads them every time it starts.
        var isKept = variable != SqlPasswords.SetupVariable;
        var dialog = new PasswordDialog($"Password di {login}", isKept ? "È un utente di SQL Server. Resta su questo server, cifrata." : "È un utente di SQL Server. Serve solo ora e non viene salvata.");
        return Ask(dialog) ? dialog.Password : null;
    });

    private static SqlPasswords ReadEnvironment()
    {
        try
        {
            return SqlPasswords.FromEnvironment();
        }
        catch (InvalidDataException)
        {
            return new SqlPasswords(); // One of the two without the other: the window asks for them.
        }
    }

    private void ChooseSqlSignIn()
    {
        var dialog = new SqlSignInDialog(_signIn, _passwords, onlySetup: _choice?.Editable is not null);
        if (Ask(dialog))
        {
            (_signIn, _passwords) = (dialog.ApplyTo(_signIn), dialog.Passwords());
            _pages[Page.Database][FieldProblems.SignIn].Mark(null);
            _pages[Page.Database][TrialKey].Mark(null);
            ShowSqlSignIn();
        }
    }

    private void ShowSqlSignIn() => _signInText.Text = (string.IsNullOrEmpty(_signIn.SqlSetupLogin) ? "Tu con il tuo account di Windows" : $"Tu con l'utente di SQL Server {_signIn.SqlSetupLogin}")
        + (_signIn.UseSqlLogins ? ", sito e processi con utenti di SQL Server." : ", sito e processi con i loro.");

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool FreeConsole();

    private sealed record CertificateChoice(string Thumbprint, string Description)
    {
        public override string ToString() => Description;
    }
}
