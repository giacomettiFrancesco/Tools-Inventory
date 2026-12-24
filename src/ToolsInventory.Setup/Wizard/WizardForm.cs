using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Wizard;

/// <summary>
/// The guided procedure: what to do, data, checks, result. It only collects answers and shows progress; the work is done by
/// the same commands as the silent mode.
/// </summary>
public sealed partial class WizardForm : Form
{
    private const int FieldWidth = 440;
    private const int TextWidth = 660;
    private const int RailWidth = 200;
    private readonly Payload? _payload;
    private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 16), Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _hint = WizardStyle.NewLabel("", WizardStyle.Muted, TextWidth);
    private readonly Callout _callout = new();
    private readonly ProgressBar _progress = new() { Width = TextWidth, Height = 6, Margin = new Padding(0, 0, 0, 12), Visible = false, MarqueeAnimationSpeed = 30, AccessibleName = "Avanzamento" };
    private readonly Panel _content = new() { Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel _rail = new() { Dock = DockStyle.Left, Width = RailWidth, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20, 22, 8, 0) };
    private readonly Button _back = WizardStyle.NewButton("Indietro");
    private readonly Button _next = WizardStyle.NewPrimaryButton("Avanti");
    private readonly Button _close = WizardStyle.NewButton("Chiudi");
    private readonly Button _details;
    private readonly Button _openSite;

    /// <summary>What the engine does, step by step.</summary>
    private readonly StepList _steps = new() { Visible = false };

    /// <summary>The same, as the silent mode writes it: to copy it for whoever has to help.</summary>
    private readonly TextBox _output = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Dock = DockStyle.Fill,
        Visible = false,
        Font = new Font("Consolas", 9.5f),
        BackColor = SystemColors.Window,
        AccessibleName = "Dettaglio tecnico",
    };

    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly ComboBox _certificates = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = FieldWidth };
    private readonly CheckBox _untrustedSql = NewBox("Accetto un certificato di SQL Server non verificato (sconsigliato, resta segnalato)");
    private readonly CheckBox _unencryptedMail = NewBox("Accetto un server di posta senza cifratura (sconsigliato, resta segnalato)");
    private readonly CheckBox _serverLost = NewBox("Il server attivo è spento o perso");
    private readonly CheckBox _backupDone = NewBox("Una copia di oggi del database esiste già");
    private readonly FlowLayoutPanel _choices = NewPage();
    private readonly TextBox _folder = new() { Width = FieldWidth, Text = Empty.DataDirectory, AccessibleName = "Cartella delle impostazioni di questo server" };
    private readonly Label _signInText = new() { AutoSize = true, MaximumSize = new Size(FieldWidth, 0), Anchor = AnchorStyles.Left };

    /// <summary>The pages with values to write, and what each of them asks.</summary>
    private readonly Dictionary<Page, DataPage> _pages;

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

    /// <summary>The checks have passed: the command can run.</summary>
    private bool _ready;

    /// <summary>The answer about the download, asked with every plan.</summary>
    private bool _download;

    public WizardForm(Payload? payload)
    {
        _payload = payload;
        _passwords = _fromEnvironment.Copy();
        Text = "Installazione di Tools Inventory";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(940, 680);
        MinimumSize = new Size(940, 640);
        StartPosition = FormStartPosition.CenterScreen;
        (BackColor, ForeColor) = (WizardStyle.Background, WizardStyle.Text);
        if (WizardStyle.LoadIcon() is { } icon)
        {
            Icon = icon;
        }

        _details = WizardStyle.NewSmallButton("Mostra dettagli", ToggleDetails);
        _openSite = WizardStyle.NewSmallButton("Apri il sito", OpenSite);
        _pages = BuildPages();

        // A fixed height: made to measure it would change with what each page shows.
        var buttons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 50, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 12, 0, 0) };
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var tools = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        _details.Margin = new Padding(0);
        tools.Controls.AddRange([_details, _openSite]);
        var moves = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        moves.Controls.AddRange([_back, _next, _close]);
        buttons.Controls.AddRange([tools, moves]);

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        _hint.Margin = new Padding(0, 0, 0, 12);
        header.Controls.AddRange([_title, _hint, _callout, _serverLost, _backupDone, _progress]);
        _content.Controls.AddRange([_choices, .. _pages.Values.Select(p => p.Panel), _steps, _output]);
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 20, 24, 16) };
        root.Controls.AddRange([_content, header, buttons]);
        _rail.BackColor = WizardStyle.Primary;
        Controls.AddRange([root, _rail]);

        _close.Click += (_, _) => Close();
        _back.Click += (_, _) => GoBack();
        _serverLost.Click += async (_, _) => await RunAsync(plan: true);
        _backupDone.Click += async (_, _) => await RunAsync(plan: true);
        _folder.Leave += (_, _) => FillChoices();
        _next.Click += async (_, _) => await NextAsync();
        FormClosing += (_, e) => e.Cancel = _busy; // Closing in the middle would leave the server half installed.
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
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var form = new WizardForm(Payload.Embedded());
            System.Windows.Forms.Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA); // Required by the file dialogs.
        thread.Start();
        thread.Join();
        return 0;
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
        AllowUntrustedSqlCertificate = _untrustedSql.Checked,
        AllowUnencryptedMail = _unencryptedMail.Checked,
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
        _untrustedSql.Checked = answers.AllowUntrustedSqlCertificate;
        _unencryptedMail.Checked = answers.AllowUnencryptedMail;
        _fields["secretsGroup"].Text = answers.SecretsGroup ?? "";
        _fields["backupDirectory"].Text = answers.BackupDirectory ?? "";
        LoadCertificates(answers.CertificateThumbprint);
        foreach (var page in _pages.Values)
        {
            page.Rows.ForEach(r => r.Mark(null));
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

    private Dictionary<Page, DataPage> BuildPages()
    {
        var pages = new Dictionary<Page, DataPage>
        {
            [Page.Site] = new([
                NewText("siteHost", "Nome del sito", "", "Per esempio strumenti.azienda.local, non il nome del server."),
                new FieldRow("certificateThumbprint", "Certificato del sito", _certificates, "Per quel nome, con la chiave privata. Importa... lo carica da un file PFX.", WizardStyle.NewSmallButton("Importa...", ImportCertificate)),
                NewText("installDirectory", "Cartella del programma", Empty.InstallDirectory, "", isAdvanced: true),
                NewText("dataDirectory", "Cartella delle impostazioni", Empty.DataDirectory, "", isAdvanced: true),
                new FieldRow("allowUnencryptedMail", "", _unencryptedMail, "", isAdvanced: true),
            ]),
            [Page.Accounts] = new([
                NewText("webAccount", "Account del sito (gMSA)", "", @"DOMINIO\nome$"),
                NewText("jobsAccount", "Account dei processi (gMSA)", "", @"DOMINIO\nome$, diverso da quello del sito."),
                NewText("administratorsGroup", "Gruppo degli amministratori", "", @"DOMINIO\gruppo. Chi ne fa parte apre il pannello di amministrazione."),
                NewText("secretsGroup", "Gruppo dei due account (facoltativo)", "", "Serve solo se il server di posta chiede una password."),
            ]),
            [Page.Database] = new([
                NewText("sqlServer", "Istanza SQL Server", "", @"server,porta oppure server\istanza."),
                NewText("database", "Database", Empty.Database, ""),
                new FieldRow(FieldProblems.SignIn, "Accesso a SQL Server", _signInText, "", WizardStyle.NewSmallButton("Cambia...", ChooseSqlSignIn)),
                new FieldRow(TrialKey, "", WizardStyle.NewSmallButton("Prova connessione", async () => await TryDatabaseAsync()), "Non modifica nulla."),
                NewText("backupDirectory", "Cartella per le copie (facoltativa)", "", "Come la vede SQL Server. Serve per aggiornare o spostare il database.", isAdvanced: true),
                new FieldRow("allowUntrustedSqlCertificate", "", _untrustedSql, "", isAdvanced: true),
            ]),
        };
        foreach (var row in pages.Values.SelectMany(p => p.Rows).Where(r => r.Input is TextBox or ComboBox))
        {
            row.Input.TextChanged += (_, _) =>
            {
                row.Mark(null);
                ForgetTrial();
            };
            row.Input.Leave += (_, _) =>
            {
                if (row.Input.Text.Trim().Length > 0) // One still empty is not wrong yet.
                {
                    row.Mark(FieldProblems.Of(Answers()).FirstOrDefault(p => p.Keys is [var only] && only == row.Key).Text);
                }
            };
        }

        _certificates.SelectedIndexChanged += (_, _) => pages[Page.Site][CertificateKey].Mark(null);
        _untrustedSql.CheckedChanged += (_, _) =>
        {
            pages[Page.Database]["allowUntrustedSqlCertificate"].Mark(null);
            ForgetTrial();
        };
        return pages;

        // It was about other values.
        void ForgetTrial() => pages[Page.Database][TrialKey].Mark(null);

        FieldRow NewText(string key, string label, string value, string hint, bool isAdvanced = false)
        {
            var box = new TextBox { Width = FieldWidth, Text = value };
            _fields[key] = box;
            return new FieldRow(key, label, box, hint, isAdvanced: isAdvanced);
        }
    }

    private const string CertificateKey = "certificateThumbprint";
    private const string TrialKey = "trial";

    private void FillChoices()
    {
        var folder = _folder.Text.Trim();
        IReadOnlyList<Choice> choices = ForNewServer;
        SetupAnswers? recorded = null;
        try
        {
            var journal = new SetupJournal(new SetupContext(Empty with { DataDirectory = folder }, Payload.Named("0")).JournalPath);
            choices = ChoicesFor(journal, _payload?.Version);
            recorded = journal.IsComplete ? journal.Recorded : null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Warn(error.Message);
        }

        if (recorded is not null || folder != _found.Folder)
        {
            _loaded = recorded; // Otherwise what has been read from a database stays, also what the window does not show.
        }

        _found = (folder, recorded is not null);
        if (_choices.Controls.OfType<RadioButton>().Select(b => b.Tag as Choice).SequenceEqual(choices))
        {
            return; // The same: what is selected stays so.
        }

        _choices.Controls.Remove(_folder);
        foreach (var control in _choices.Controls.Cast<Control>().ToList())
        {
            control.Dispose();
        }

        foreach (var choice in choices)
        {
            var button = new RadioButton { Text = choice.Title, Tag = choice, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 0), AccessibleDescription = choice.Description };
            button.CheckedChanged += (_, _) => ShowButtons();
            _choices.Controls.Add(button);
            var description = WizardStyle.NewLabel(choice.Description, WizardStyle.Muted, TextWidth - 30);
            description.Margin = new Padding(18, 0, 0, 4);
            _choices.Controls.Add(description);
        }

        _choices.Controls.Add(new Label { Text = _folder.AccessibleName, AutoSize = true, Margin = new Padding(0, 20, 0, 3) });
        _choices.Controls.Add(_folder);
    }

    /// <summary>The pages of a command, in order. To connect to an installation the database comes first: it knows the rest.</summary>
    internal static IReadOnlyList<Page> PagesOf(Choice? choice) => choice switch
    {
        null => [Page.Choice],
        { Command: "attach" } => [Page.Choice, Page.Database, Page.Site, Page.Accounts, Page.Checks, Page.Result],
        { Command: "verify" or "uninstall" } => [Page.Choice, Page.Result],
        { Editable: [] } => [Page.Choice, Page.Checks, Page.Result],
        { Command: "configure" } => [Page.Choice, Page.Site, Page.Accounts, Page.Database, Page.Checks, Page.Result],
        { Command: "move-database" } => [Page.Choice, Page.Database, Page.Checks, Page.Result],
        _ => [Page.Choice, Page.Site, Page.Accounts, Page.Database, Page.Checks, Page.Result],
    };

    private void Show(Page page)
    {
        _page = page;
        var pages = PagesOf(_choice);
        (_title.Text, _hint.Text) = page switch
        {
            Page.Choice => ("Che cosa vuoi fare?", "Prima di modificare qualcosa vedrai sempre l'elenco di ciò che cambia."),
            Page.Site => ("Il sito", _choice!.Command == "install" ? "Il nome DNS e il certificato devono già esistere." : "Controlla i valori e correggi ciò che su questo server è diverso."),
            Page.Accounts => ("Account e gruppi", _choice!.Command == "install" ? "Devono già esistere in Active Directory: Setup non li crea e non li modifica." : "Controlla i valori e correggi ciò che su questo server è diverso."),
            Page.Database when _choice is { Command: "attach" } => ("Il database dell'installazione", "Gli altri valori vengono letti da lì: poi li controlli."),
            Page.Database when _choice is { Command: "move-database" } => ("Dove spostare il database", _choice.Description),
            Page.Database when _choice is { Command: "configure" } => ("Il database", $"In uso: {_loaded?.Database} su {_loaded?.SqlServer}. Per cambiarlo scegli Sposta il database."),
            Page.Database => ("Il database", "Lo crea Setup, oppure lo prepara prima chi gestisce SQL Server."),
            Page.Checks => ("Riepilogo", "Controllo in corso: non viene modificato nulla."),
            _ => (_choice!.Title, "In corso. Non spegnere il server."),
        };
        _serverLost.Visible = page == Page.Checks && _choice?.Command == "activate";
        _backupDone.Visible = page == Page.Checks && _choice?.Command is "activate" or "update";
        ShowWarnings();
        ShowRail(pages);
        foreach (var (key, data) in _pages)
        {
            data.Panel.Visible = key == page;
        }

        _choices.Visible = page == Page.Choice;
        ShowProgress(details: false);
        _openSite.Visible = false;
        ShowButtons();
        ActiveControl = page switch
        {
            Page.Choice => _choices.Controls.OfType<RadioButton>().FirstOrDefault(b => b.Checked) ?? (Control)_folder,
            Page.Checks or Page.Result => _back,
            _ => _pages[page].Rows.FirstOrDefault(r => r.IsOffered && r.Input is TextBox or ComboBox)?.Input ?? _next,
        };
    }

    /// <summary>What prevents any command, said before asking for anything.</summary>
    private void ShowWarnings() => _callout.Show(
        _page != Page.Choice ? "" : _payload is null ? Program.NoPackage
            : !PrerequisitesStep.IsAdministrator ? "Setup non ha i diritti per lavorare su questo server. Chiudi, poi aprilo di nuovo con Esegui come amministratore." : "",
        WizardStyle.Warning, TextWidth);

    private void ShowRail(IReadOnlyList<Page> pages)
    {
        foreach (var control in _rail.Controls.Cast<Control>().ToList())
        {
            control.Dispose();
        }

        Add("Tools Inventory", 13, FontStyle.Bold, 0);
        Add(_payload is null ? "" : $"Versione {_payload.Version}", 9, FontStyle.Regular, 22);
        var current = pages.ToList().IndexOf(_page);
        for (var i = 0; i < pages.Count; i++)
        {
            var name = pages[i] switch
            {
                Page.Choice => "Operazione",
                Page.Site => "Sito",
                Page.Accounts => "Account",
                Page.Database => "Database",
                Page.Checks => "Riepilogo",
                _ => "Esito",
            };
            var (mark, state) = i < current ? ("✓", "fatto") : i == current ? ("●", "in corso") : ("○", "da fare");
            Add($"{mark}  {name}", 10.5f, i == current ? FontStyle.Bold : FontStyle.Regular, 12).AccessibleName = $"{name}: {state}";
        }

        Label Add(string text, float size, FontStyle style, int below)
        {
            var label = new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = WizardStyle.OnPrimary, Font = new Font("Segoe UI Symbol", size, style), Margin = new Padding(0, 0, 0, below) };
            _rail.Controls.Add(label);
            return label;
        }
    }

    private void ShowProgress(bool details)
    {
        var isShown = _page is Page.Checks or Page.Result;
        (_steps.Visible, _output.Visible, _details.Visible) = (isShown && !details, isShown && details, isShown);
        _details.Text = details ? "Nascondi dettagli" : "Mostra dettagli";
    }

    private void ToggleDetails() => ShowProgress(details: !_output.Visible);

    private void ShowButtons()
    {
        (_next.Text, _next.Visible) = _page switch
        {
            Page.Checks => (_ready ? _choice!.Action : "Riprova", true),
            Page.Result => ("", false),
            _ => ("Avanti", true),
        };
        _next.Enabled = !_busy && (_page != Page.Choice || Selected is not null);
        _back.Text = _page == Page.Result ? "Torna all'inizio" : "Indietro";
        _back.Enabled = !_busy && _page != Page.Choice;
        _close.Enabled = !_busy;
        _serverLost.Enabled = _backupDone.Enabled = !_busy;
        // Nothing that changes the server can start with a key pressed once too often.
        AcceptButton = _page is Page.Checks or Page.Result ? null : _next;
    }

    private Choice? Selected => _choices.Controls.OfType<RadioButton>().FirstOrDefault(b => b.Checked)?.Tag as Choice;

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
            Warn(Program.NoPackage);
            return;
        }

        switch (_page)
        {
            case Page.Choice when Selected is { } selected:
                Choose(selected);
                if (selected.Command == "uninstall"
                    && MessageBox.Show(this, $"Rimuovere {_loaded!.SiteName} da questo server? Il database non viene toccato.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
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

        first.Input.Select();
        _pages[page].Panel.ScrollControlIntoView(first);
        return true;
    }

    /// <summary>Goes to the first page with a wrong value: some are seen only when all of them are there.</summary>
    private bool HasProblems()
    {
        foreach (var page in PagesOf(_choice).Where(_pages.ContainsKey))
        {
            if (_pages[page].Rows.Where(r => r.IsOffered).Select(r => r.Key).Intersect(FieldProblems.Of(Answers()).SelectMany(p => p.Keys)).Any())
            {
                Show(page);
                return MarkProblems(page);
            }
        }

        if (FieldProblems.Of(Answers()) is { Count: > 0 } hidden)
        {
            Warn("Alcuni valori dell'installazione non vanno bene e da qui non si cambiano:" + Environment.NewLine + string.Join(Environment.NewLine, Answers().Problems().Select(p => "- " + p)));
            return hidden.Count > 0;
        }

        return false;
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

    private void Choose(Choice choice)
    {
        (_choice, _proposed, _ready) = (choice, null, false);
        (_serverLost.Checked, _backupDone.Checked) = (false, false);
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
        SetBusy(true);
        try
        {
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

            trial.Tell("Lettura dell'installazione in corso...", WizardStyle.Muted);
            Fill(await Task.Run(() => SetupRequest.OfDatabaseAsync(fields, CancellationToken.None, _passwords)));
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
            trial.Mark(SqlTrial.Explain(error));
            _passwords = _fromEnvironment.Copy(); // It may have been a wrong password: it is asked again.
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        {
            trial.Mark(error.Message);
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
        trial.Tell("Connessione in corso...", WizardStyle.Muted);
        SetBusy(true);
        try
        {
            var context = new SetupContext(typed, _payload) { Passwords = _passwords };
            var (works, text) = await Task.Run(() => SqlTrial.RunAsync(context, mustExist: _choice?.Command is "attach" or "configure", CancellationToken.None));
            trial.Tell(text, works ? WizardStyle.Good : WizardStyle.Danger);
            if (!works)
            {
                _passwords = _fromEnvironment.Copy(); // It may have been a wrong password: it is asked again.
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool MayDownload() => MessageBox.Show(
        this,
        "Su questo server manca ASP.NET Core Hosting Bundle, un componente di Microsoft necessario al sito." + Environment.NewLine + Environment.NewLine
            + $"Vuoi che Setup lo scarichi da {HostingBundleDownload.Host}? Lo scaricherà solo quando darai il via, dopo averti mostrato il piano." + Environment.NewLine + Environment.NewLine
            + "Con No, scaricalo tu da un altro computer e metti il file accanto a Setup.",
        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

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

        var planned = plan ? 0 : _steps.Lines.Count(l => l.Kind == LineKind.Planned);
        _ready = false;
        _steps.Clear();
        _output.Clear();
        Show(plan ? Page.Checks : Page.Result);
        SetBusy(true);
        // Only a new installation does exactly what the plan says, one line for each step.
        var isCounted = choice.Command is "install" or "attach" && planned > 0;
        (_progress.Style, _progress.Value, _progress.Maximum, _progress.Visible) = (isCounted ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee, 0, Math.Max(planned, 1), true);
        using var log = new LineWriter(line => BeginInvoke(() => Append(line)));
        var context = new SetupContext(Answers(), _payload!) { Passwords = _passwords };
        var options = new SetupOptions(plan, _serverLost.Checked, _backupDone.Checked, choice.TestCopy, _download);
        // Scripts for the administrator of SQL Server go where they are easy to find.
        var scripts = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        try
        {
            if (choice.Command is "verify" or "uninstall")
            {
                var done = await Task.Run(() => Program.ExecuteAsync(choice.Command, context, scripts, log, options)) == 0;
                (_title.Text, _hint.Text) = (choice.Command, done) switch
                {
                    ("verify", true) => ("Tutto funziona", $"Il rapporto è in {context.ReportPath}."),
                    ("verify", _) => ("La verifica segnala errori", "Ogni errore indica il rimedio."),
                    (_, true) => ("Rimosso", "Restano il database, il certificato e le funzionalità di Windows."),
                    _ => ("Rimozione non completa", "Risolvi la causa indicata e ripeti."),
                };
                Conclude(done);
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
            (_title.Text, _hint.Text) = _ready ? ("Riepilogo", $"Finora non è stato modificato nulla. Leggi che cosa farà Setup, poi scegli {choice.Action}.")
                : ("Ci sono punti da risolvere", "Non è stato modificato nulla. Risolvi i punti elencati, poi scegli Riprova. Con Indietro correggi i valori.");
            _steps.ShowWhatCounts();
        }
#pragma warning disable CA1031 // Last barrier of the window: the message must reach the user.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Append($"[errore] {error.Message}");
            (_title.Text, _hint.Text) = ("Non riuscito", plan ? "Non è stato modificato nulla." : "Setup si è fermato per un motivo imprevisto. Torna all'inizio: vedrai che cosa si può fare.");
            Conclude(done: false);
        }
        finally
        {
            _progress.Visible = false;
            SetBusy(false);
            ActiveControl = _back;
        }
    }

    private async Task ReportAsync(SetupContext context, SetupOutcome outcome, TextWriter log)
    {
        if (outcome is not (SetupOutcome.Completed or SetupOutcome.AlreadyInstalled))
        {
            _title.Text = "Non riuscito";
            _hint.Text = outcome switch
            {
                SetupOutcome.RolledBack => "Il server è tornato allo stato di partenza.",
                SetupOutcome.ChecksFailed => "Risolvi i punti elencati e riprova. Il server funziona come prima.",
                _ => "Il server non è tornato del tutto allo stato di partenza. Torna all'inizio e riprova: Setup riprenderà da lì.",
            };
            Conclude(done: false);
            return;
        }

        _steps.Finish(well: true);
        _hint.Text = "Verifica in corso.";
        _progress.Style = ProgressBarStyle.Marquee;
        var failed = await Task.Run(() => Program.VerifyAsync(Program.InstalledContext(context), log)) != 0;
        var isWaiting = _choice is { Command: "attach", TestCopy: false };
        _title.Text = failed ? "Fatto, ma la verifica segnala errori" : "Fatto";
        _hint.Text = $"Il rapporto è in {context.ReportPath}.";
        Conclude(!failed, NextSteps(context, isWaiting));
        _openSite.Visible = !isWaiting;
    }

    private string NextSteps(SetupContext context, bool isWaiting) => string.Join(Environment.NewLine, isWaiting
        ? ["Questo server è in attesa. Prossimi passi:", "1. Provalo come amministratore.", "2. Torna all'inizio e scegli Attiva questo server: da quel momento scrive solo questo."]
        : _choice!.Command == "install"
        ? ["Prossimi passi:", $"1. Apri {context.SiteUrl} dal PC di un amministratore.", "2. In Ruoli assegna i gruppi: finché non lo fai entrano solo gli amministratori.", "3. In Posta indica il server. Le mail restano spente finché non le accendi in Regole."]
        : new[] { $"Apri {context.SiteUrl} dal PC di un utente e controlla che tutto funzioni." });

    /// <summary>What counts, above the list: what has gone wrong, or what to do next.</summary>
    private void Conclude(bool done, string next = "")
    {
        _steps.Finish(done);
        if (done)
        {
            _callout.Show(next, WizardStyle.Good, TextWidth);
        }
        else
        {
            const int most = 3;
            var problems = _steps.Problems;
            _callout.Show(
                string.Join(Environment.NewLine, problems.Take(most)) + (problems.Count > most ? $"{Environment.NewLine}Altri {problems.Count - most} sono nell'elenco." : ""),
                WizardStyle.Danger, TextWidth);
        }

        _steps.ShowWhatCounts();
    }

    private void Append(string line)
    {
        if (IsDisposed)
        {
            return;
        }

        _output.AppendText(line + Environment.NewLine);
        var shown = EngineLine.Parse(line);
        _steps.Add(shown);
        if (shown.Kind == LineKind.Running && _progress.Style == ProgressBarStyle.Continuous)
        {
            _progress.Value = Math.Min(_progress.Value + 1, _progress.Maximum);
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
            Warn(error.Message);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UseWaitCursor = busy;
        foreach (var page in _pages.Values)
        {
            page.Panel.Enabled = !busy;
        }

        ShowButtons();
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
        using var dialog = new OpenFileDialog { Filter = "Certificato con chiave privata|*.pfx;*.p12", Title = "Importa certificato" };
        if (dialog.ShowDialog(this) != DialogResult.OK || PasswordDialog.Ask(this, "Password del certificato", "La password serve solo ora e non viene salvata.") is not { } password)
        {
            return;
        }

        try
        {
            // The key cannot be exported again from this server. The password is used here and forgotten.
            using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                dialog.FileName, password, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Add(certificate);
            LoadCertificates(certificate.Thumbprint);
        }
        catch (CryptographicException error)
        {
            Warn($"Il certificato non è stato importato: {error.Message}");
        }
    }

    /// <summary>Asks for the passwords that the command needs and nobody has typed yet. False if the user gives up.</summary>
    private bool Complete(string command, SetupAnswers answers)
    {
        return _passwords.Complete(command, answers, (login, _) => PasswordDialog.Ask(this, $"Password di {login}", $"Password dell'utente di SQL Server {login}"));
    }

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
        using var dialog = new SqlSignInDialog(_signIn, _passwords, onlySetup: _choice?.Editable is not null);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            (_signIn, _passwords) = (dialog.ApplyTo(_signIn), dialog.Passwords());
            _pages[Page.Database][FieldProblems.SignIn].Mark(null);
            _pages[Page.Database][TrialKey].Mark(null);
            ShowSqlSignIn();
        }
    }

    private void ShowSqlSignIn() => _signInText.Text = (string.IsNullOrEmpty(_signIn.SqlSetupLogin) ? "Tu con il tuo account di Windows" : $"Tu con l'utente di SQL Server {_signIn.SqlSetupLogin}")
        + (_signIn.UseSqlLogins ? ", sito e processi con utenti di SQL Server." : ", sito e processi con i loro.");

    private void Warn(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static CheckBox NewBox(string text) => new() { AutoSize = true, Text = text };

    private static FlowLayoutPanel NewPage() => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Visible = false };

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool FreeConsole();

    private sealed record CertificateChoice(string Thumbprint, string Description)
    {
        public override string ToString() => Description;
    }

    /// <summary>A page of values. Those rarely needed appear only when somebody asks for them, or when they are not as proposed.</summary>
    private sealed class DataPage
    {
        private readonly Button _more;

        public DataPage(List<FieldRow> rows)
        {
            Rows = rows;
            _more = WizardStyle.NewSmallButton("", () =>
            {
                IsOpen = !IsOpen;
                Arrange();
            });
            _more.Margin = new Padding(0, 0, 0, 12);
            Panel.Controls.AddRange([.. rows.Where(r => !r.IsAdvanced), _more, .. rows.Where(r => r.IsAdvanced)]);
            Arrange();
        }

        public FlowLayoutPanel Panel { get; } = NewPage();
        public List<FieldRow> Rows { get; }
        public bool IsOpen { get; set; }
        public FieldRow this[string key] => Rows.Find(r => r.Key == key)!;

        public void Arrange()
        {
            Rows.ForEach(r => r.Visible = r.IsOffered && (IsOpen || !r.IsAdvanced));
            _more.Visible = Rows.Any(r => r is { IsAdvanced: true, IsOffered: true });
            _more.Text = IsOpen ? "Nascondi le opzioni avanzate" : "Opzioni avanzate...";
        }
    }
}
