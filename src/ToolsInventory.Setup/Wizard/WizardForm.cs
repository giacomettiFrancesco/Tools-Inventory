using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ToolsInventory.Setup.Wizard;

/// <summary>
/// The guided installation: data, checks, result. It only collects answers and shows progress; the work is done by the
/// same engine as the silent mode.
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

    private readonly TableLayoutPanel _form;

    /// <summary>What the window does not show (ports, addresses, names) stays as it was in the file.</summary>
    private SetupAnswers? _loaded;
    private Page _page;
    private bool _busy;

    public WizardForm(Payload? payload)
    {
        _payload = payload;
        Text = "Tools Inventory - Installazione";
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 710);
        MinimumSize = new Size(820, 710);
        StartPosition = FormStartPosition.CenterScreen;

        _form = BuildForm();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([_close, _next, _back]);
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        header.Controls.AddRange([_title, _hint]);
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 20, 24, 16) };
        root.Controls.AddRange([_content, header, buttons]);
        Controls.Add(root);

        _close.Click += (_, _) => Close();
        _back.Click += (_, _) => Show(Page.Data);
        _next.Click += async (_, _) => await NextAsync();
        FormClosing += (_, e) => e.Cancel = _busy; // Closing in the middle would leave the server half installed.
        LoadCertificates(null);
        Show(Page.Data);
    }

    private enum Page
    {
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
    };

    public void Fill(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        _loaded = answers;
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
        LoadCertificates(answers.CertificateThumbprint);
    }

    private TableLayoutPanel BuildForm()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true };
        AddText("siteHost", "Nome del sito", "", "per esempio strumenti.azienda.local, non il nome del server");
        AddRow("Certificato del sito", _certificates, NewSmallButton("Importa...", ImportCertificate));
        AddText("webAccount", "Account del sito (gMSA)", "", @"DOMINIO\nome$");
        AddText("jobsAccount", "Account dei processi (gMSA)", "", @"DOMINIO\nome$");
        AddText("administratorsGroup", "Gruppo degli amministratori", "", @"DOMINIO\gruppo");
        AddText("secretsGroup", "Gruppo dei due account", "", "facoltativo: serve solo se il server di posta chiede una password");
        AddText("sqlServer", "Istanza SQL Server", "", "server,porta");
        AddText("database", "Database", "ToolsInventory", "");
        AddRow("", _untrustedSql, null);
        AddRow("", _unencryptedMail, null);
        AddText("installDirectory", "Cartella del programma", @"C:\Program Files\ToolsInventory", "");
        AddText("dataDirectory", "Cartella delle impostazioni", @"C:\ProgramData\ToolsInventory", "");
        var files = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        files.Controls.AddRange([NewSmallButton("Carica risposte...", LoadAnswers), NewSmallButton("Salva risposte...", SaveAnswers)]);
        AddRow("", files, null);
        return table;

        void AddText(string key, string label, string value, string placeholder)
        {
            var box = new TextBox { Width = FieldWidth, Text = value, PlaceholderText = placeholder, AccessibleName = label };
            _fields[key] = box;
            AddRow(label, box, null);
        }

        void AddRow(string label, Control control, Control? extra)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 12, 7) });
            table.Controls.Add(control);
            table.Controls.Add(extra ?? new Label { AutoSize = true });
        }
    }

    private void Show(Page page)
    {
        _page = page;
        (_title.Text, _hint.Text) = page switch
        {
            Page.Data => ("Dati dell'installazione", "Gli account, il gruppo, il certificato e il nome DNS devono già esistere. Qui non si scrive mai una password."),
            Page.Checks => ("Controlli e piano", "Finora non è stato modificato nulla. Leggi cosa farà Setup, poi scegli Installa."),
            _ => ("Esito", "Il rapporto resta nella cartella delle impostazioni, in setup\\verify.txt."),
        };
        _content.Controls.Clear();
        _content.Controls.Add(page == Page.Data ? _form : _output);
        _back.Enabled = page == Page.Checks;
        _next.Visible = page != Page.Result;
        _next.Text = page == Page.Checks ? "Installa" : "Avanti";
        _next.Enabled = true;
    }

    private async Task NextAsync()
    {
        if (_payload is null)
        {
            Warn(Program.NoPackage);
            return;
        }

        var answers = Answers();
        var problems = answers.Problems();
        if (_page == Page.Data && problems.Count > 0)
        {
            Warn(string.Join(Environment.NewLine, problems.Select(p => "- " + p)));
            return;
        }

        var installing = _page == Page.Checks;
        Show(installing ? Page.Result : Page.Checks);
        _output.Clear();
        SetBusy(true);
        var log = new ControlWriter(_output);
        var context = new SetupContext(answers, _payload);
        try
        {
            var outcome = await Task.Run(() => Program.NewEngine(
                context, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), log).Install(planOnly: !installing));
            if (!installing && outcome == SetupOutcome.AlreadyInstalled)
            {
                Show(Page.Result);
                await ReportAsync(context, outcome, log);
                return;
            }

            if (!installing)
            {
                SetBusy(false);
                _next.Enabled = outcome == SetupOutcome.Planned;
                _hint.Text = outcome == SetupOutcome.Planned ? _hint.Text : "Risolvi i punti elencati, torna indietro e riprova. Non è stato modificato nulla.";
                return;
            }

            await ReportAsync(context, outcome, log);
        }
#pragma warning disable CA1031 // Last barrier of the window: the message must reach the user.
        catch (Exception error)
#pragma warning restore CA1031
        {
            log.WriteLine($"[errore] {error.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ReportAsync(SetupContext context, SetupOutcome outcome, TextWriter log)
    {
        if (outcome is not (SetupOutcome.Completed or SetupOutcome.AlreadyInstalled))
        {
            _title.Text = "Installazione non riuscita";
            _hint.Text = outcome == SetupOutcome.RolledBack
                ? "Il server è tornato allo stato di partenza, tranne le funzionalità di Windows e il database vuoto."
                : "Qualcosa non è stato rimosso: esegui di nuovo Setup, che riprenderà dalla pulizia.";
            return;
        }

        log.WriteLine();
        log.WriteLine("Verifica in corso...");
        var failed = await Program.VerifyAsync(context, log) != 0;
        _title.Text = failed ? "Installato, ma la verifica segnala errori" : "Installazione completata";
        _hint.Text = failed ? "Ogni errore indica il rimedio." : $"Apri {context.SiteUrl} dal PC di un amministratore. Le mail restano spente.";
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UseWaitCursor = busy;
        _close.Enabled = !busy;
        _next.Enabled = !busy;
        _back.Enabled = !busy && _page == Page.Checks;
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
        if (dialog.ShowDialog(this) != DialogResult.OK || PasswordDialog.Ask(this) is not { } password)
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
    private readonly TextBox _password = new() { UseSystemPasswordChar = true, Width = 300, AccessibleName = "Password del certificato" };

    private PasswordDialog()
    {
        Text = "Password del certificato";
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
        panel.Controls.AddRange([new Label { Text = "La password serve solo ora e non viene salvata.", AutoSize = true }, _password, buttons]);
        Controls.Add(panel);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public static string? Ask(IWin32Window owner)
    {
        using var dialog = new PasswordDialog();
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._password.Text : null;
    }
}
