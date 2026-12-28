using System.Text.RegularExpressions;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Application.Mail;

/// <summary>What the administrator decides about statuses, reminders and uploads (FR-062). After the installation no mail leaves.</summary>
public sealed record Rules
{
    /// <summary>Days before the due date in which an instrument is "due soon".</summary>
    public int DueSoonDays { get; init; } = 30;
    public IReadOnlyList<int> ReminderDaysBefore { get; init; } = [30, 7, 0];
    public int ReminderRepeatDays { get; init; } = 7;

    /// <summary>Who receives the weekly summary, the unsuitable instruments and the reminders that nobody else can receive.</summary>
    public IReadOnlyList<string> ManagerAddresses { get; init; } = [];
    public int MaximumDocumentMegabytes { get; init; } = (int)(CalibrationDocument.MaximumBytes / (1024 * 1024));
    public bool MailOn { get; init; }
}

public enum MailEncryption
{
    /// <summary>The connection starts in clear and must become encrypted before anything else is said.</summary>
    StartTls = 1,

    /// <summary>Encrypted from the first byte.</summary>
    Tls = 2,

    /// <summary>Only if Setup has granted the exception, and never with a password (SEC-12).</summary>
    None = 3,
}

/// <summary>The relay (FR-065). The password is not here: it can be written and never read back (SEC-17).</summary>
public sealed record MailServer
{
    public string Server { get; init; } = "";
    public int Port { get; init; } = 25;
    public MailEncryption Encryption { get; init; } = MailEncryption.StartTls;
    public string Sender { get; init; } = "";
    public string? UserName { get; init; }

    public bool IsConfigured() => Server.Length > 0;
}

/// <param name="Value">The setting, or its initial value when it has never been saved.</param>
/// <param name="Version">To notice that somebody else has changed it. Empty when never saved.</param>
/// <param name="HasSecret">A password is stored beside it.</param>
public sealed record Stored<T>(T Value, string Version, bool HasSecret);

/// <summary>The settings of the panel that live in the database. Read at every use: a change is effective at once.</summary>
public interface IPanelSettings
{
    Task<Stored<Rules>> ReadRulesAsync(CancellationToken cancellationToken);

    Task<Stored<MailServer>> ReadMailServerAsync(CancellationToken cancellationToken);

    Task<Stored<DocumentTexts>> ReadDocumentTextsAsync(CancellationToken cancellationToken);

    Task<Stored<AcceptedWarnings>> ReadAcceptedWarningsAsync(CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work. Fails if the version is not the stored one.</summary>
    Task SaveAsync(Rules rules, string version, CancellationToken cancellationToken);

    /// <inheritdoc cref="SaveAsync(Rules, string, CancellationToken)"/>
    Task SaveAsync(DocumentTexts texts, string version, CancellationToken cancellationToken);

    /// <inheritdoc cref="SaveAsync(Rules, string, CancellationToken)"/>
    Task SaveAsync(AcceptedWarnings warnings, string version, CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work. The secret replaces the stored one, null included.</summary>
    Task SaveAsync(MailServer server, byte[]? secret, bool keepSecret, string version, CancellationToken cancellationToken);
}

/// <summary>What only Setup decides about the mail (SEC-12, SEC-16).</summary>
public interface IMailLimits
{
    bool AllowsUnencrypted { get; }

    bool IsAllowed(string server, int port);
}

/// <summary>Encrypts with keys that only the service accounts can use.</summary>
public interface ISecretProtector
{
    /// <exception cref="SecretUnavailableException">There is no way to protect the keys: nothing must be saved.</exception>
    byte[] Protect(string secret);

    /// <exception cref="SecretUnavailableException">This account cannot read it.</exception>
    string Unprotect(byte[] secret);
}

public sealed class SecretUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public static partial class MailAddresses
{
    public const int MaximumLength = 254;

    /// <summary>
    /// Only a plain address: no name, no comments, nothing that could add a header. Stricter than the standard on purpose:
    /// what is accepted here must also be accepted by the library that writes the message and by the servers.
    /// </summary>
    public static bool IsValid(string? address) => address is { Length: <= MaximumLength } && Plain().IsMatch(address);

    [GeneratedRegex(@"\A[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();
}

public sealed class ReadPanelSettings(ICaller caller, IPanelSettings settings)
{
    public Task<Stored<Rules>> RulesAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return settings.ReadRulesAsync(cancellationToken);
    }

    public Task<Stored<DocumentTexts>> DocumentTextsAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return settings.ReadDocumentTextsAsync(cancellationToken);
    }

    public Task<Stored<MailServer>> MailServerAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return settings.ReadMailServerAsync(cancellationToken);
    }
}

/// <summary>For whoever uploads a document: the only rule that is not a matter of administrators.</summary>
public sealed class ReadUploadLimit(ICaller caller, IPanelSettings settings)
{
    public async Task<int> MegabytesAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.RecordCalibration);
        return (await settings.ReadRulesAsync(cancellationToken)).Value.MaximumDocumentMegabytes;
    }
}

public sealed class SaveRules(ICaller caller, IUnitOfWork unitOfWork, IPanelSettings settings, ISecurityEvents events)
{
    private const int MaximumThresholds = 10;
    private const int MaximumAddresses = 20;
    private const int LargestMegabytes = (int)(CalibrationDocument.MaximumBytes / (1024 * 1024));

    public async Task ExecuteAsync(Rules rules, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rules);
        caller.Demand(Operation.Administer);
        var clean = rules with
        {
            ReminderDaysBefore = [.. rules.ReminderDaysBefore.Distinct().OrderDescending()],
            ManagerAddresses = [.. rules.ManagerAddresses.Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)],
        };
        var problems = Problems(clean);
        if (clean.MailOn && !(await settings.ReadMailServerAsync(cancellationToken)).Value.IsConfigured())
        {
            problems[nameof(Rules.MailOn)] = "Prima configura il server di posta.";
        }

        if (problems.Count > 0)
        {
            throw new InvalidFieldsException(problems);
        }

        events.SettingChanged("Rules", $"mail {(clean.MailOn ? "on" : "off")}, due soon {clean.DueSoonDays}, reminders {string.Join(' ', clean.ReminderDaysBefore)} then every {clean.ReminderRepeatDays}, managers {clean.ManagerAddresses.Count}, upload {clean.MaximumDocumentMegabytes} MB");
        await PanelSettings.SaveAsync(unitOfWork, token => settings.SaveAsync(clean, version, token), cancellationToken);
    }

    private static Dictionary<string, string> Problems(Rules rules)
    {
        var problems = new Dictionary<string, string>();
        Require(rules.DueSoonDays is >= 1 and <= 365, nameof(Rules.DueSoonDays), "Da 1 a 365 giorni.");
        Require(rules.ReminderRepeatDays is >= 1 and <= 90, nameof(Rules.ReminderRepeatDays), "Da 1 a 90 giorni.");
        Require(rules.MaximumDocumentMegabytes is >= 1 and <= LargestMegabytes, nameof(Rules.MaximumDocumentMegabytes), $"Da 1 a {LargestMegabytes} MB.");
        // Before the window the status is "valid", which has no reminders: the threshold would never be used (DEC-010).
        Require(
            rules.ReminderDaysBefore.Count is > 0 and <= MaximumThresholds && rules.ReminderDaysBefore.All(d => d >= 0 && d <= rules.DueSoonDays),
            nameof(Rules.ReminderDaysBefore), $"Da 1 a {MaximumThresholds} soglie, ciascuna tra 0 e i giorni di \"In scadenza\".");
        Require(
            rules.ManagerAddresses.Count <= MaximumAddresses && rules.ManagerAddresses.All(MailAddresses.IsValid),
            nameof(Rules.ManagerAddresses), $"Un indirizzo per riga, al massimo {MaximumAddresses}. Controlla che siano scritti bene.");
        Require(!rules.MailOn || rules.ManagerAddresses.Count > 0, nameof(Rules.ManagerAddresses), "Per accendere le mail serve almeno un indirizzo.");
        return problems;

        void Require(bool condition, string field, string message)
        {
            if (!condition)
            {
                problems.TryAdd(field, message);
            }
        }
    }
}

public sealed class SaveMailServer(
    ICaller caller, IUnitOfWork unitOfWork, IPanelSettings settings, IMailLimits limits, ISecretProtector protector, ISecurityEvents events)
{
    public const string PasswordField = "Password";
    private const int MaximumLength = 200;

    /// <param name="server">New values.</param>
    /// <param name="password">New password, or empty to keep the stored one.</param>
    /// <param name="version">Version shown to the user.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(MailServer server, string? password, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        caller.Demand(Operation.Administer);
        var clean = server with
        {
            Server = server.Server.Trim(),
            Sender = server.Sender.Trim(),
            UserName = string.IsNullOrWhiteSpace(server.UserName) ? null : server.UserName.Trim(),
        };
        var stored = await settings.ReadMailServerAsync(cancellationToken);
        var problems = Problems(clean);
        var given = !string.IsNullOrEmpty(password);
        // Otherwise whoever controls the panel could send the stored password to a server of theirs (SEC-17).
        var sameDestination = stored.HasSecret && string.Equals(stored.Value.Server, clean.Server, StringComparison.OrdinalIgnoreCase)
            && stored.Value.Port == clean.Port && stored.Value.UserName == clean.UserName;
        if (clean.UserName is null && given)
        {
            problems[nameof(MailServer.UserName)] = "Con una password serve l'utente.";
        }
        else if (clean.UserName is not null && !given && !sameDestination)
        {
            problems[PasswordField] = stored.HasSecret
                ? "Hai cambiato server, porta o utente: scrivi di nuovo la password."
                : "Con un utente serve la password. Se il server di posta non la chiede, lascia vuoto l'utente.";
        }
        else if (password?.Length > MaximumLength)
        {
            problems[PasswordField] = $"Al massimo {MaximumLength} caratteri.";
        }

        if (problems.Count > 0)
        {
            throw new InvalidFieldsException(problems);
        }

        byte[]? secret = null;
        if (given)
        {
            try
            {
                secret = protector.Protect(password!);
            }
            catch (SecretUnavailableException error)
            {
                throw new InvalidFieldsException(new Dictionary<string, string> { [PasswordField] = error.Message });
            }
        }

        events.SettingChanged("Mail server", $"{clean.Server}:{clean.Port}, {clean.Encryption}, sender {clean.Sender}, {(clean.UserName is null ? "no password" : given ? "new password" : "same password")}");
        await PanelSettings.SaveAsync(
            unitOfWork, token => settings.SaveAsync(clean, secret, keepSecret: clean.UserName is not null && !given, version, token), cancellationToken);
    }

    private Dictionary<string, string> Problems(MailServer server)
    {
        var problems = new Dictionary<string, string>();
        if (!limits.IsAllowed(server.Server, server.Port))
        {
            problems[nameof(MailServer.Server)] = "Questo server o questa porta non sono ammessi. Suffissi DNS e porte si stabiliscono con Setup.";
        }

        if (!MailAddresses.IsValid(server.Sender))
        {
            problems[nameof(MailServer.Sender)] = "Scrivi un indirizzo valido.";
        }

        if (server.UserName?.Length > MaximumLength)
        {
            problems[nameof(MailServer.UserName)] = $"Al massimo {MaximumLength} caratteri.";
        }

        if (!Enum.IsDefined(server.Encryption) || (server.Encryption == MailEncryption.None && !limits.AllowsUnencrypted))
        {
            problems[nameof(MailServer.Encryption)] = "La connessione deve essere cifrata. L'eccezione si concede solo con Setup.";
        }
        else if (server.Encryption == MailEncryption.None && server.UserName is not null)
        {
            problems[nameof(MailServer.Encryption)] = "Con un utente la connessione deve essere cifrata. Se il server di posta non chiede una password, lascia vuoto l'utente.";
        }

        return problems;
    }
}

internal static class PanelSettings
{
    public static async Task SaveAsync(IUnitOfWork unitOfWork, Func<CancellationToken, Task> save, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.RunAsync(Operation.Administer, save, cancellationToken);
        }
        catch (Exception error) when (error is ConcurrentChangeException or DuplicateValueException)
        {
            throw new BusinessRuleException("Qualcun altro ha appena cambiato queste impostazioni. Ricarica la pagina e controlla.");
        }
    }
}
