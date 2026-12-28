using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Mail;

namespace ToolsInventory.Web.Pages.Admin;

public sealed record MailServerInput
{
    public string? Server { get; init; }
    public int? Port { get; init; }
    public MailEncryption Encryption { get; init; }
    public string? Sender { get; init; }
    public string? UserName { get; init; }

    /// <summary>Ticked only for a server that asks for it. Otherwise user and password are not even read.</summary>
    public bool WithPassword { get; init; }
}

/// <summary>The password is only ever received: the page says whether there is one, never which (SEC-17).</summary>
[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class PostaModel(ReadPanelSettings read, SaveMailServer save, SendTestMail test, IMailLimits limits) : PageModel
{
    public MailServerInput Input { get; private set; } = new();

    public string Version { get; private set; } = "";

    public bool Saved { get; private set; }

    public bool HasPassword { get; private set; }

    /// <summary>A server has been saved: only then a test makes sense.</summary>
    public bool IsConfigured { get; private set; }

    public string? Problem { get; private set; }

    public string? Recipient { get; private set; }

    public (bool Sent, string Text)? TestResult { get; private set; }

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    public IEnumerable<string> Warnings
    {
        get
        {
            if (HasPassword && (Input.Server ?? "").EndsWith(".office365.com", StringComparison.OrdinalIgnoreCase))
            {
                yield return "Exchange Online sta disattivando l'invio con nome utente e password. Usa un connettore o un relay interno, che non chiedono password.";
            }

            if (Input.Encryption == MailEncryption.None)
            {
                yield return "I messaggi viaggiano senza cifratura, per l'eccezione concessa con Setup.";
            }
        }
    }

    public IEnumerable<FormField> Fields =>
    [
        Field(nameof(Input.Server), "Server", Input.Server, "Nome DNS completo.") with { Required = true, MaximumLength = 253 },
        Field(nameof(Input.Port), "Porta", Input.Port?.ToString(CultureInfo.InvariantCulture), null) with { Type = "number", Required = true, Minimum = 1, Maximum = 65535 },
        Field(nameof(Input.Encryption), "Cifratura", Input.Encryption.ToString(), null) with
        {
            Required = true,
            Options =
            [
                (nameof(MailEncryption.StartTls), "STARTTLS (porte 25 e 587)"), (nameof(MailEncryption.Tls), "TLS dall'inizio (porta 465)"),
                .. limits.AllowsUnencrypted ? [(nameof(MailEncryption.None), "Nessuna, sconsigliata")] : Array.Empty<(string, string)>(),
            ],
        },
        Field(nameof(Input.Sender), "Indirizzo del mittente", Input.Sender, "Nelle mail compare accanto al nome dell'applicativo, che si cambia in Aspetto.") with { Type = "email", Required = true, MaximumLength = MailAddresses.MaximumLength },
    ];

    public IEnumerable<FormField> Credentials =>
    [
        Field(nameof(Input.UserName), "Utente", Input.UserName, "Quello dato da chi gestisce la posta. Non è il nome del mittente.") with { MaximumLength = 200 },
        Field(SaveMailServer.PasswordField, "Password", null, HasPassword ? "Ce n'è una salvata, che non si può rileggere. Lascia vuoto per tenerla." : null)
            with { Type = "password", MaximumLength = 200 },
    ];

    public async Task OnGetAsync(bool salvato, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        Saved = salvato;
    }

    public async Task<IActionResult> OnPostSaveAsync(
        [FromForm(Name = "")] MailServerInput input, [FromForm] string? password, [FromForm] string? version, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        (Input, Version) = (input, version ?? "");
        try
        {
            var server = new MailServer
            {
                Server = input.Server ?? "",
                Port = input.Port ?? 0,
                Encryption = input.Encryption,
                Sender = input.Sender ?? "",
                UserName = input.WithPassword ? input.UserName : null,
            };
            await save.ExecuteAsync(server, input.WithPassword ? password : null, Version, cancellationToken);
            return RedirectToPage(new { salvato = true });
        }
        catch (InvalidFieldsException error)
        {
            Errors = error.Problems;
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }

        return Page();
    }

    public async Task OnPostTestAsync(string? recipient, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        Recipient = recipient;
        try
        {
            var problem = await test.ExecuteAsync(recipient, cancellationToken);
            TestResult = problem is null ? (true, "Il server di posta ha accettato il messaggio. Controlla che arrivi.") : (false, problem);
        }
        catch (BusinessRuleException error)
        {
            TestResult = (false, error.Message);
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var stored = await read.MailServerAsync(cancellationToken);
        var server = stored.Value;
        (Version, HasPassword, IsConfigured) = (stored.Version, stored.HasSecret, server.IsConfigured());
        Input = new MailServerInput { Server = server.Server, Port = server.Port, Encryption = server.Encryption, Sender = server.Sender, UserName = server.UserName, WithPassword = server.UserName is not null };
    }

    private FormField Field(string name, string label, string? value, string? help) => new(name, label, value) { Help = help, Error = Errors.GetValueOrDefault(name) };
}
