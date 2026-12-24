namespace ToolsInventory.Setup.Wizard;

/// <summary>How to sign in to SQL Server: with Windows accounts, as proposed, or with logins and passwords of SQL Server.</summary>
public sealed class SqlSignInDialog : Form
{
    private const int FieldWidth = 330;
    private readonly CheckBox _setup = NewBox("Per installare uso un utente di SQL Server, non il mio account di Windows");
    private readonly CheckBox _application = NewBox("Anche il sito e i processi entrano con utenti di SQL Server");
    private readonly CheckBox _given = NewBox("I due utenti li ha già creati chi gestisce SQL Server");
    private readonly TextBox _setupLogin = NewField("Utente di chi installa");
    private readonly TextBox _setupPassword = NewField("Password di chi installa", secret: true);
    private readonly TextBox _webLogin = NewField("Utente del sito");
    private readonly TextBox _webPassword = NewField("Password del sito", secret: true);
    private readonly TextBox _jobsLogin = NewField("Utente dei processi");
    private readonly TextBox _jobsPassword = NewField("Password dei processi", secret: true);

    /// <param name="answers">Values to start from.</param>
    /// <param name="passwords">Already typed in this window.</param>
    /// <param name="onlySetup">The installation exists: how it signs in cannot change, who runs Setup can.</param>
    public SqlSignInDialog(SetupAnswers answers, SqlPasswords passwords, bool onlySetup)
    {
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(passwords);
        Text = "Accesso a SQL Server";
        Font = new Font("Segoe UI", 9.75f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        (_setup.Checked, _setupLogin.Text, _setupPassword.Text) = (!string.IsNullOrEmpty(answers.SqlSetupLogin), answers.SqlSetupLogin ?? "", passwords.Setup ?? "");
        (_application.Checked, _given.Checked) = (answers.UseSqlLogins, !string.IsNullOrEmpty(answers.SqlWebLogin));
        (_webLogin.Text, _jobsLogin.Text) = (answers.SqlWebLogin ?? "", answers.SqlJobsLogin ?? "");
        (_webPassword.Text, _jobsPassword.Text) = passwords.Application is { } both ? both : ("", "");

        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(16) };
        AddWide(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = "Se SQL Server è nel dominio lascia tutto vuoto: con gli account di Windows non ci sono password da custodire. Gli utenti di SQL Server servono per un'istanza fuori dal dominio." });
        AddWide(_setup);
        AddField(_setupLogin);
        AddField(_setupPassword);
        AddWide(_application);
        AddWide(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(20, 0, 0, 6), Text = "Li crea Setup, con password casuali che nessuno deve conoscere, cifrate su questo server." });
        AddWide(_given);
        AddField(_webLogin);
        AddField(_webPassword);
        AddField(_jobsLogin);
        AddField(_jobsPassword);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Annulla", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        AddWide(buttons);
        Controls.Add(table);
        (AcceptButton, CancelButton) = (ok, cancel);

        foreach (var box in (CheckBox[])[_setup, _application, _given])
        {
            box.CheckedChanged += (_, _) => Restrict();
        }

        Restrict();

        void Restrict()
        {
            _application.Enabled = !onlySetup;
            _given.Enabled = !onlySetup && _application.Checked;
            _setupLogin.Enabled = _setupPassword.Enabled = _setup.Checked;
            _webLogin.Enabled = _jobsLogin.Enabled = !onlySetup && _application.Checked && _given.Checked;
            _webPassword.Enabled = _jobsPassword.Enabled = _application.Checked && _given.Checked;
        }

        void AddWide(Control control)
        {
            table.Controls.Add(control);
            table.SetColumnSpan(control, 2);
        }

        void AddField(TextBox field)
        {
            table.Controls.Add(new Label { Text = field.AccessibleName, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(20, 6, 12, 6) });
            table.Controls.Add(field);
        }
    }

    /// <summary>The answers with what has been chosen here. The passwords are not among them.</summary>
    public SetupAnswers ApplyTo(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var given = _application.Checked && _given.Checked;
        return answers with
        {
            SqlSetupLogin = _setup.Checked ? _setupLogin.Text.Trim() : null,
            UseSqlLogins = _application.Checked,
            SqlWebLogin = given ? _webLogin.Text.Trim() : null,
            SqlJobsLogin = given ? _jobsLogin.Text.Trim() : null,
        };
    }

    public SqlPasswords Passwords() => new()
    {
        Setup = _setup.Checked && _setupPassword.Text.Length > 0 ? _setupPassword.Text : null,
        Application = _application.Checked && _given.Checked && _webPassword.Text.Length > 0 && _jobsPassword.Text.Length > 0 ? (_webPassword.Text, _jobsPassword.Text) : null,
    };

    private static CheckBox NewBox(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 12, 0, 3) };

    private static TextBox NewField(string name, bool secret = false) => new() { AccessibleName = name, Width = FieldWidth, UseSystemPasswordChar = secret };
}
