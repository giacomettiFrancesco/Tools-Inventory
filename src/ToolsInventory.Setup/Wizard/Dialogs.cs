using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace ToolsInventory.Setup.Wizard;

/// <summary>A question: title, what it is about, what to write if anything, and the answers. See <see cref="Shell.AskAsync"/>.</summary>
internal class DialogCard : ContentControl
{
    private readonly TaskCompletionSource<bool> _answer = new();
    private readonly StackPanel _content = new();
    private readonly Button _yes;
    private readonly Button _no;
    private readonly bool _startsOnNo;

    /// <param name="title">What it is about.</param>
    /// <param name="yes">What the button does, in one word.</param>
    /// <param name="no">Null when there is only one answer.</param>
    /// <param name="tone">An icon next to the title, or null.</param>
    /// <param name="startsOnNo">For what cannot be undone: a key pressed once too often changes nothing.</param>
    /// <param name="takesAway">The answer removes something: the button is red.</param>
    protected DialogCard(string title, string yes, string? no = "Annulla", Tone? tone = null, bool startsOnNo = false, bool takesAway = false)
    {
        (Focusable, _startsOnNo) = (false, startsOnNo);
        (HorizontalAlignment, VerticalAlignment, MaxWidth) = (HorizontalAlignment.Center, VerticalAlignment.Center, 600);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetIsDialog(this, true);
        this.Named(title);

        _yes = Theme.Button(yes, () => _answer.TrySetResult(true), takesAway ? "Ti.Button.Danger" : "Ti.Button.Primary");
        _no = Theme.Button(no ?? "", () => _answer.TrySetResult(false));
        KeyDown += OnKey;
        _no.Visibility = no is null ? Visibility.Collapsed : Visibility.Visible;
        _yes.Margin = new Thickness(10, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_no);
        buttons.Children.Add(_yes);

        var heading = Theme.Text(title, "Ti.Title");
        (heading.FontSize, heading.LineHeight) = (19, 26);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        _content.Children.Add(heading);
        FrameworkElement body = _content;
        if (tone is { } color)
        {
            var side = new DockPanel();
            var mark = new StepMark(color switch { Tone.Good => StepState.Done, Tone.Warning => StepState.Warning, _ => StepState.Problem });
            side.Children.Add(new Viewbox { Width = 28, Height = 28, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top, Child = mark });
            side.Children.Add(_content);
            body = side;
        }

        body.Margin = new Thickness(26, 22, 26, 22);
        var foot = new Border { Child = buttons, Padding = new Thickness(26, 14, 26, 14), BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 7, 7) };
        foot.Colored(Border.BackgroundProperty, "Ti.Canvas").Colored(Border.BorderBrushProperty, "Ti.Line");
        var all = new DockPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        all.Children.Add(foot);
        all.Children.Add(body);
        Content = new Border { Child = all }.Styled("Ti.Dialog");
    }

    public Task<bool> Answer => _answer.Task;

    /// <summary>As the button that changes nothing.</summary>
    public void GiveUp() => _answer.TrySetResult(false);

    /// <summary>
    /// Not IsDefault and IsCancel: the page below has a default button too, and with two of them Enter would only go from one to
    /// the other. On a button Enter presses that one.
    /// </summary>
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Enter)
        {
            e.Handled = true;
            if (e.Key == Key.Escape || !_startsOnNo)
            {
                _answer.TrySetResult(e.Key == Key.Enter);
            }
        }
    }

    /// <summary>Puts the keyboard where the answer starts.</summary>
    public void Start()
    {
        UpdateLayout();
        (_startsOnNo ? _no : First ?? _yes).Focus();
    }

    /// <summary>Where to write first, or null.</summary>
    protected virtual FrameworkElement? First => null;

    protected void Add(FrameworkElement element) => _content.Children.Add(element);
}

/// <summary>Something to know, or a question with two answers.</summary>
internal sealed class MessageDialog : DialogCard
{
    public MessageDialog(string title, string text, Tone? tone, string yes = "OK", string? no = null, bool startsOnNo = false, bool takesAway = false)
        : base(title, yes, no, tone, startsOnNo, takesAway)
    {
        ArgumentNullException.ThrowIfNull(text);
        Width = 530;
        foreach (var paragraph in text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            Add(Theme.Text(paragraph, margin: new Thickness(0, 8, 0, 0)));
        }
    }
}

internal sealed class PasswordDialog : DialogCard
{
    private readonly PasswordBox _password = new PasswordBox { Margin = new Thickness(0, 6, 0, 0) }.Styled("Ti.PasswordBox");

    public PasswordDialog(string title, string text)
        : base(title, "OK")
    {
        Width = 440;
        Add(Theme.Text(text, "Ti.Body", "Ti.Muted", new Thickness(0, 6, 0, 0)));
        Add(Theme.Text("Password", "Ti.Strong", margin: new Thickness(0, 18, 0, 0)));
        Add(_password.Named(title));
    }

    public string Password => _password.Password;

    protected override FrameworkElement First => _password;
}

/// <summary>How to sign in to SQL Server: with Windows accounts, as proposed, or with logins and passwords of SQL Server.</summary>
internal sealed class SqlSignInDialog : DialogCard
{
    private readonly CheckBox _setup = DataPage.NewBox("Per installare uso un utente di SQL Server, non il mio account di Windows", style: "Ti.Strong");
    private readonly CheckBox _application = DataPage.NewBox("Anche il sito e i processi entrano con utenti di SQL Server", style: "Ti.Strong");
    private readonly CheckBox _given = DataPage.NewBox("I due utenti li ha già creati chi gestisce SQL Server");
    private readonly TextBlock _created = Theme.Text("Li crea Setup, con password casuali che nessuno deve conoscere, cifrate su questo server.", "Ti.Note", margin: new Thickness(28, 3, 0, 0));
    private readonly Pair _setupPair = new("Utente di chi installa", "Password di chi installa");
    private readonly Pair _webPair = new("Utente del sito", "Password del sito");
    private readonly Pair _jobsPair = new("Utente dei processi", "Password dei processi");

    /// <param name="answers">Values to start from.</param>
    /// <param name="passwords">Already typed in this window.</param>
    /// <param name="onlySetup">The installation exists: how it signs in cannot change, who runs Setup can.</param>
    public SqlSignInDialog(SetupAnswers answers, SqlPasswords passwords, bool onlySetup)
        : base("Accesso a SQL Server", "OK")
    {
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(passwords);
        (_setup.IsChecked, _application.IsChecked, _given.IsChecked) = (!string.IsNullOrEmpty(answers.SqlSetupLogin), answers.UseSqlLogins, !string.IsNullOrEmpty(answers.SqlWebLogin));
        _setupPair.Values = (answers.SqlSetupLogin ?? "", passwords.Setup ?? "");
        _webPair.Values = (answers.SqlWebLogin ?? "", passwords.Application?.Web ?? "");
        _jobsPair.Values = (answers.SqlJobsLogin ?? "", passwords.Application?.Jobs ?? "");
        Width = 600;
        Add(Theme.Text("Se SQL Server è nel dominio lascia tutto vuoto: con gli account di Windows non ci sono password da custodire. Gli utenti di SQL Server servono per un'istanza fuori dal dominio.", "Ti.Note", margin: new Thickness(0, 6, 0, 14)));
        Add(Theme.Rule());
        Space(_setup, 14, 0);
        Add(_setup);
        Space(_setupPair, 10, 14, 28);
        Add(_setupPair);
        Add(Theme.Rule());
        Space(_application, 14, 0);
        Add(_application);
        Add(_created);
        Space(_given, 10, 0, 28);
        Add(_given);
        Space(_webPair, 10, 0, 56);
        Add(_webPair);
        Space(_jobsPair, 8, 0, 56);
        Add(_jobsPair);
        foreach (var box in (CheckBox[])[_setup, _application, _given])
        {
            box.Checked += (_, _) => Restrict();
            box.Unchecked += (_, _) => Restrict();
        }

        Restrict();

        void Restrict()
        {
            var isGiven = AreGiven;
            _created.Visibility = isGiven ? Visibility.Collapsed : Visibility.Visible;
            _application.IsEnabled = !onlySetup;
            _given.IsEnabled = !onlySetup && _application.IsChecked == true;
            _setupPair.Allow(_setup.IsChecked == true, _setup.IsChecked == true);
            _webPair.Allow(!onlySetup && isGiven, isGiven);
            _jobsPair.Allow(!onlySetup && isGiven, isGiven);
        }

        static void Space(FrameworkElement element, double above, double below, double left = 0) => element.Margin = new Thickness(left, above, 0, below);
    }

    protected override FrameworkElement First => _setup;

    /// <summary>The answers with what has been chosen here. The passwords are not among them.</summary>
    public SetupAnswers ApplyTo(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return answers with
        {
            SqlSetupLogin = _setup.IsChecked == true ? _setupPair.Values.Login : null,
            UseSqlLogins = _application.IsChecked == true,
            SqlWebLogin = AreGiven ? _webPair.Values.Login : null,
            SqlJobsLogin = AreGiven ? _jobsPair.Values.Login : null,
        };
    }

    public SqlPasswords Passwords() => new()
    {
        Setup = _setup.IsChecked == true && _setupPair.Values.Password is { Length: > 0 } setup ? setup : null,
        Application = AreGiven && _webPair.Values.Password is { Length: > 0 } web && _jobsPair.Values.Password is { Length: > 0 } jobs ? (web, jobs) : null,
    };

    private bool AreGiven => _application.IsChecked == true && _given.IsChecked == true;
    /// <summary>A login and its password on one line.</summary>
    private sealed class Pair : Grid
    {
        private readonly TextBox _login;
        private readonly PasswordBox _password = new PasswordBox().Styled("Ti.PasswordBox");
        private readonly TextBlock _loginName;
        private readonly TextBlock _passwordName;

        public Pair(string loginName, string passwordName)
        {
            _login = DataPage.NewText().Named(loginName);
            _password.Named(passwordName);
            _loginName = Theme.Text(loginName, "Ti.Note");
            _passwordName = Theme.Text(passwordName, "Ti.Note");
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            ColumnDefinitions.Add(new ColumnDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _loginName.Margin = _passwordName.Margin = new Thickness(0, 0, 0, 3);
            Children.Add(_loginName);
            Children.Add(_passwordName.At(column: 2));
            Children.Add(_login.At(row: 1));
            Children.Add(_password.At(1, 2));
        }

        public (string Login, string Password) Values
        {
            get => (_login.Text.Trim(), _password.Password);
            set => (_login.Text, _password.Password) = (value.Login ?? "", value.Password ?? "");
        }

        public void Allow(bool login, bool password)
        {
            (_login.IsEnabled, _password.IsEnabled) = (login, password);
            _loginName.SetResourceReference(TextBlock.ForegroundProperty, login ? "Ti.Muted" : "Ti.DisabledText");
            _passwordName.SetResourceReference(TextBlock.ForegroundProperty, password ? "Ti.Muted" : "Ti.DisabledText");
        }
    }
}
