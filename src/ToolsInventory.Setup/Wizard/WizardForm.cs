using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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
    private const int FieldWidth = 420;
    private readonly Payload? _payload;
    private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _hint = new() { AutoSize = true, MaximumSize = new Size(760, 0), Margin = new Padding(0, 0, 0, 12) };
    private readonly Panel _content = new() { Dock = DockStyle.Fill };
    private readonly Button _back = NewButton("Indietro");
    private readonly Button _next = NewButton("Avanti");
    private readonly Button _close = NewButton("Chiudi");
    private readonly TextBox _output = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9.5f),
        BackColor = SystemColors.Window,
        AccessibleName = "Avanzamento",
    };

    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly ComboBox _certificates = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = FieldWidth,
        AccessibleName = "Certificato del sito",
    };

    private readonly CheckBox _untrustedSql = new()
    {
        AutoSize = true,
        Text = "Accetto un certificato di SQL Server non verificato (sconsigliato, resta segnalato)",
    };

    private readonly CheckBox _unencryptedMail = new()
    {
        AutoSize = true,
        Text = "Accetto un server di posta senza cifratura (sconsigliato, resta segnalato)",
    };

    private readonly CheckBox _serverLost = new() { AutoSize = true, Text = "Il server attivo è spento o perso", Visible = false };
    private readonly CheckBox _backupDone = new() { AutoSize = true, Text = "Una copia di oggi del database esiste già", Visible = false };
    private readonly FlowLayoutPanel _choices = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly TextBox _folder = new() { Width = FieldWidth, Text = Empty.DataDirectory, AccessibleName = "Cartella delle impostazioni di questo server" };
    private readonly Button _import;
    private readonly Button _sqlSignIn;

    /// <summary>Those of the environment variables, as in the silent mode.</summary>
    private readonly SqlPasswords _fromEnvironment = ReadEnvironment();

    /// <summary>Forgotten when the window closes.</summary>
    private SqlPasswords _passwords;
    private readonly TableLayoutPanel _form;

    /// <summary>What has been chosen, or null before.</summary>
    private Choice? _choice;

    /// <summary>The values shown come from the database of the installation, and the user is checking them.</summary>
    private bool _proposed;

    /// <summary>What the window does not show (ports, addresses, names) stays as it was in the file.</summary>
    private SetupAnswers? _loaded;
    private Page _page;
    private bool _busy;

    /// <summary>The answer about the download, asked with every plan.</summary>
    private bool _download;

    public WizardForm(Payload? payload)
    {
        _payload = payload;
        _passwords = _fromEnvironment.Copy();
        Text = "Tools Inventory";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 710);
        MinimumSize = new Size(820, 710);
        StartPosition = FormStartPosition.CenterScreen;

        _import = NewSmallButton("Importa...", ImportCertificate);
        _sqlSignIn = NewSmallButton("Accesso...", ChooseSqlSignIn);
        _sqlSignIn.AccessibleDescription = "Con account di Windows, o con utenti e password di SQL Server";
        _form = BuildForm();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([_close, _next, _back]);
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        header.Controls.AddRange([_title, _hint, _serverLost, _backupDone]);
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 20, 24, 16) };
        root.Controls.AddRange([_content, header, buttons]);
        Controls.Add(root);

        _close.Click += (_, _) => Close();
        _back.Click += (_, _) => Show(_page == Page.Checks && _choice!.Editable is not [] ? Page.Data : Page.Choice);
        _serverLost.Click += async (_, _) => await RunAsync(plan: true);
        _backupDone.Click += async (_, _) => await RunAsync(plan: true);
        _folder.Leave += (_, _) => FillChoices();
        _next.Click += async (_, _) => await NextAsync();
        FormClosing += (_, e) => e.Cancel = _busy; // Closing in the middle would leave the server half installed.
        LoadCertificates(null);
        FillChoices();
        Show(Page.Choice);
    }

    private enum Page
    {
        Choice,
        Data,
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
    public sealed record Choice(string Command, string Title, string Description, IReadOnlyList<string>? Editable, bool TestCopy = false);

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
    }

    private TableLayoutPanel BuildForm()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true };
        AddText("siteHost", "Nome del sito", "", "per esempio strumenti.azienda.local, non il nome del server");
        AddRow("Certificato del sito", _certificates, _import);
        AddText("webAccount", "Account del sito (gMSA)", "", @"DOMINIO\nome$");
        AddText("jobsAccount", "Account dei processi (gMSA)", "", @"DOMINIO\nome$");
        AddText("administratorsGroup", "Gruppo degli amministratori", "", @"DOMINIO\gruppo");
        AddText("secretsGroup", "Gruppo dei due account", "", "facoltativo: serve solo se il server di posta chiede una password");
        AddText("sqlServer", "Istanza SQL Server", "", "server,porta", _sqlSignIn);
        AddText("database", "Database", "ToolsInventory", "");
        AddText("backupDirectory", "Cartella per le copie", "", "facoltativa: come la vede SQL Server, per aggiornare o spostare il database");
        AddRow("", _untrustedSql, null);
        AddRow("", _unencryptedMail, null);
        AddText("installDirectory", "Cartella del programma", @"C:\Program Files\ToolsInventory", "");
        AddText("dataDirectory", "Cartella delle impostazioni", @"C:\ProgramData\ToolsInventory", "");
        var files = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        files.Controls.AddRange([NewSmallButton("Carica risposte...", LoadAnswers), NewSmallButton("Salva risposte...", SaveAnswers)]);
        AddRow("", files, null);
        return table;

        void AddText(string key, string label, string value, string placeholder, Control? extra = null)
        {
            var box = new TextBox { Width = FieldWidth, Text = value, PlaceholderText = placeholder, AccessibleName = label };
            _fields[key] = box;
            AddRow(label, box, extra);
        }

        void AddRow(string label, Control control, Control? extra)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 12, 7) });
            table.Controls.Add(control);
            table.Controls.Add(extra ?? new Label { AutoSize = true });
        }
    }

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

        _loaded = recorded;
        _choices.Controls.Clear();
        foreach (var choice in choices)
        {
            var button = new RadioButton { Text = choice.Title, Tag = choice, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 0), AccessibleDescription = choice.Description };
            button.CheckedChanged += (_, _) => _next.Enabled = true;
            _choices.Controls.Add(button);
            _choices.Controls.Add(new Label { Text = choice.Description, AutoSize = true, MaximumSize = new Size(720, 0), Margin = new Padding(20, 0, 0, 2) });
        }

        _choices.Controls.Add(new Label { Text = "Cartella delle impostazioni di questo server", AutoSize = true, Margin = new Padding(0, 20, 0, 3) });
        _choices.Controls.Add(_folder);
        _next.Enabled = false;
    }

    private void Show(Page page)
    {
        _page = page;
        (_title.Text, _hint.Text) = page switch
        {
            Page.Choice => ("Che cosa vuoi fare?", _payload is null ? Program.NoPackage : $"Questo pacchetto contiene la versione {_payload.Version}. Prima di modificare qualcosa vedrai sempre l'elenco di ciò che cambia."),
            Page.Data when _choice is { Command: "attach" } && !_proposed => (_choice.Title, "Scrivi istanza SQL e database, poi Avanti: gli altri valori vengono letti da lì."),
            Page.Data when _choice is { Command: "attach" } => (_choice.Title, "Questi sono i valori dell'installazione. Controllali e correggi ciò che su questo server è diverso, poi Avanti."),
            Page.Data => (_choice!.Title, _choice.Command == "install" ? "Gli account, il gruppo, il certificato e il nome DNS devono già esistere. Le password servono solo ora: non finiscono mai nei file di risposte." : _choice.Description),
            Page.Checks => ("Controlli e piano", "Finora non è stato modificato nulla. Leggi cosa farà Setup, poi scegli Esegui."),
            _ => ("Esito", "Il rapporto resta nella cartella delle impostazioni, in setup\\verify.txt."),
        };
        if (page == Page.Data)
        {
            Restrict();
        }

        _serverLost.Visible = page == Page.Checks && _choice?.Command == "activate";
        _backupDone.Visible = page == Page.Checks && _choice?.Command is "activate" or "update";
        _content.Controls.Clear();
        _content.Controls.Add(page switch { Page.Choice => _choices, Page.Data => _form, _ => _output });
        _back.Enabled = page is Page.Data or Page.Checks;
        _next.Visible = page != Page.Result;
        _next.Text = page == Page.Checks ? "Esegui" : "Avanti";
        _next.Enabled = page != Page.Choice || Selected is not null;
    }

    private Choice? Selected => _choices.Controls.OfType<RadioButton>().FirstOrDefault(b => b.Checked)?.Tag as Choice;

    /// <summary>What the command cannot change is shown and cannot be written.</summary>
    private void Restrict()
    {
        var onlyDatabase = _choice is { Command: "attach" } && !_proposed;
        foreach (var (name, box) in _fields)
        {
            box.Enabled = IsEditable(name);
        }

        _certificates.Enabled = _import.Enabled = IsEditable("certificateThumbprint");
        _untrustedSql.Enabled = IsEditable("allowUntrustedSqlCertificate");
        _unencryptedMail.Enabled = IsEditable("allowUnencryptedMail");

        bool IsEditable(string name) => onlyDatabase ? name is "sqlServer" or "database" or "allowUntrustedSqlCertificate"
            : _choice?.Editable is not { } editable || editable.Contains(name);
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
                if (selected.Editable is not [])
                {
                    Show(Page.Data);
                }
                else if (selected.Command == "verify")
                {
                    await RunAsync(plan: false);
                }
                else if (selected.Command != "uninstall")
                {
                    await RunAsync(plan: true);
                }
                else if (MessageBox.Show(this, $"Rimuovere {_loaded!.SiteName} da questo server? Il database non viene toccato.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    await RunAsync(plan: false);
                }

                return;
            case Page.Data when _choice is { Command: "attach" } && !_proposed:
                await ProposeAsync();
                return;
            case Page.Data:
                if (Answers().Problems() is { Count: > 0 } problems)
                {
                    Warn(string.Join(Environment.NewLine, problems.Select(p => "- " + p)));
                    return;
                }

                await RunAsync(plan: true);
                return;
            case Page.Checks:
                await RunAsync(plan: false);
                return;
        }
    }

    /// <summary>Goes to the data of a command, as if it had been chosen.</summary>
    public void Open(Choice choice)
    {
        Choose(choice);
        Show(Page.Data);
    }

    private void Choose(Choice choice)
    {
        (_choice, _proposed) = (choice, false);
        (_serverLost.Checked, _backupDone.Checked) = (false, false);
        _passwords = _fromEnvironment.Copy(); // What has been typed is asked again: it may have been wrong.
        if (_loaded is not null)
        {
            Fill(_loaded);
        }
    }

    /// <summary>Reads the installation from its database: the user only confirms.</summary>
    private async Task ProposeAsync()
    {
        SetBusy(true);
        try
        {
            var typed = Answers();
            var fields = new JsonObject
            {
                ["sqlServer"] = typed.SqlServer,
                ["database"] = typed.Database,
                ["allowUntrustedSqlCertificate"] = typed.AllowUntrustedSqlCertificate,
            };
            foreach (var (name, value) in new[] { ("sqlSetupLogin", typed.SqlSetupLogin), ("sqlWebLogin", typed.SqlWebLogin), ("sqlJobsLogin", typed.SqlJobsLogin) })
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
                return;
            }

            var answers = await Task.Run(() => SetupRequest.OfDatabaseAsync(fields, CancellationToken.None, _passwords));
            Fill(answers);
            _proposed = true;
        }
        catch (JsonException)
        {
            // An installation that has not written its values: the user fills them in.
            _proposed = true;
        }
        catch (Exception error) when (error is SqlException or InvalidDataException or InvalidOperationException)
        {
            Warn(error.Message);
        }
        finally
        {
            SetBusy(false);
        }

        Show(Page.Data);
    }

    private bool MayDownload() => MessageBox.Show(
        this,
        "Su questo server manca ASP.NET Core Hosting Bundle, un componente di Microsoft necessario al sito." + Environment.NewLine + Environment.NewLine
            + $"Vuoi che Setup lo scarichi da {HostingBundleDownload.Host}? Lo scaricherà solo quando sceglierai Esegui, dopo averti mostrato il piano." + Environment.NewLine + Environment.NewLine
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

        Show(plan ? Page.Checks : Page.Result);
        _output.Clear();
        SetBusy(true);
        var log = new ControlWriter(_output);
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
                return;
            }

            var outcome = await Task.Run(() => Program.RunAsync(choice.Command, context, scripts, log, options));
            if (!plan || outcome == SetupOutcome.AlreadyInstalled)
            {
                Show(Page.Result);
                await ReportAsync(context, outcome, log);
                return;
            }

            SetBusy(false);
            _next.Enabled = outcome == SetupOutcome.Planned;
            _hint.Text = outcome == SetupOutcome.Planned ? _hint.Text : "Risolvi i punti elencati, torna indietro e riprova. Non è stato modificato nulla.";
        }
#pragma warning disable CA1031 // Last barrier of the window: the message must reach the user.
        catch (Exception error)
#pragma warning restore CA1031
        {
            log.WriteLine($"[errore] {error.Message}");
            _next.Enabled = false;
        }
        finally
        {
            var next = _next.Enabled;
            SetBusy(false);
            _next.Enabled = next || !plan;
        }
    }

    private async Task ReportAsync(SetupContext context, SetupOutcome outcome, TextWriter log)
    {
        if (outcome is not (SetupOutcome.Completed or SetupOutcome.AlreadyInstalled))
        {
            _title.Text = "Non riuscito";
            _hint.Text = outcome switch
            {
                SetupOutcome.RolledBack => "Il server è tornato allo stato di partenza. La causa è qui sotto.",
                SetupOutcome.ChecksFailed => "Risolvi i punti elencati e riprova. Il server funziona come prima.",
                _ => "Il server non è tornato del tutto allo stato di partenza: esegui di nuovo Setup, che riprenderà da lì.",
            };
            return;
        }

        log.WriteLine();
        log.WriteLine("Verifica in corso...");
        var failed = await Task.Run(() => Program.VerifyAsync(Program.InstalledContext(context), log)) != 0;
        _title.Text = failed ? "Fatto, ma la verifica segnala errori" : "Fatto";
        _hint.Text = failed ? "Ogni errore indica il rimedio."
            : _choice is { Command: "attach", TestCopy: false } ? "Questo server è in attesa: provalo come amministratore, poi riapri Setup e scegli Attiva questo server."
            : _choice?.Command == "install" ? $"Apri {context.SiteUrl} dal PC di un amministratore. Le mail restano spente."
            : $"Apri {context.SiteUrl} dal PC di un utente.";
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UseWaitCursor = busy;
        _close.Enabled = !busy;
        _next.Enabled = !busy;
        _back.Enabled = !busy && _page is Page.Data or Page.Checks;
        _serverLost.Enabled = _backupDone.Enabled = !busy;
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
            ShowSqlSignIn();
        }
    }

    private void ShowSqlSignIn() => _sqlSignIn.Text = _signIn.UseSqlLogins || !string.IsNullOrEmpty(_signIn.SqlSetupLogin) ? "Accesso: SQL..." : "Accesso...";

    private void LoadAnswers()
    {
        using var dialog = new OpenFileDialog { Filter = "File di risposte|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            Fill(SetupAnswers.Read(dialog.FileName));
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Warn($"Il file non è valido: {error.Message}");
        }
    }

    private void SaveAnswers()
    {
        using var dialog = new SaveFileDialog { Filter = "File di risposte|*.json", FileName = "answers.json" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Answers().Write(dialog.FileName);
        }
    }

    private void Warn(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static Button NewButton(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(110, 34), Margin = new Padding(8, 0, 0, 0) };

    private static Button NewSmallButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, Margin = new Padding(0, 3, 8, 3) };
        button.Click += (_, _) => action();
        return button;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool FreeConsole();

    private sealed record CertificateChoice(string Thumbprint, string Description)
    {
        public override string ToString() => Description;
    }

    /// <summary>Shows the lines of the engine, which works on another thread.</summary>
    private sealed class ControlWriter(TextBox box) : TextWriter
    {
        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value) => Write(value.ToString());

        public override void Write(string? value)
        {
            if (value is not null && !box.IsDisposed)
            {
                box.BeginInvoke(() => box.AppendText(value.ReplaceLineEndings(Environment.NewLine)));
            }
        }

        public override void WriteLine(string? value) => Write(value + Environment.NewLine);

        public override void WriteLine() => Write(Environment.NewLine);
    }
}

internal sealed class PasswordDialog : Form
{
    private readonly TextBox _password = new() { UseSystemPasswordChar = true, Width = 300 };

    private PasswordDialog(string title, string text)
    {
        Text = _password.AccessibleName = title;
        Font = new Font("Segoe UI", 9.75f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Annulla", DialogResult = DialogResult.Cancel, AutoSize = true };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(16) };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        panel.Controls.AddRange([new Label { Text = text, AutoSize = true }, _password, buttons]);
        Controls.Add(panel);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public static string? Ask(IWin32Window owner, string title, string text)
    {
        using var dialog = new PasswordDialog(title, text);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._password.Text : null;
    }
}
