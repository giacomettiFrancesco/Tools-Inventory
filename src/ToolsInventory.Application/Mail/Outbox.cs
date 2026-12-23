using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Reminders;

namespace ToolsInventory.Application.Mail;

public enum MailKind
{
    Reminder = 1,
    WeeklySummary,
    NotSuitable,
    Test,
}

public enum MailState
{
    Pending = 1,
    Sent,

    /// <summary>Given up after a day of attempts, or refused for good by the server.</summary>
    Failed,

    /// <summary>Prepared while the mail was switched off. It never leaves (DEC-006).</summary>
    Suppressed,
}

public sealed record MailRow(int InstrumentId, string Code, string Description, string Location, DateOnly? DueDate, string? Responsible);

/// <param name="Title">Heading.</param>
/// <param name="Rows">The first instruments.</param>
/// <param name="Total">How many there are.</param>
/// <param name="ListPath">Page of the site with all of them.</param>
public sealed record MailTable(string Title, IReadOnlyList<MailRow> Rows, int Total, string ListPath);

/// <summary>What a message says. How it looks is decided when it is sent, with the appearance of that moment (FR-035).</summary>
public sealed record MailContent(string Title, IReadOnlyList<string> Paragraphs, IReadOnlyList<MailTable> Tables);

/// <param name="Kind">Kind.</param>
/// <param name="Key">The same key never enters the queue twice.</param>
/// <param name="Recipient">One for each message: an address that does not work must not stop the others.</param>
/// <param name="Subject">Subject.</param>
/// <param name="Content">Content.</param>
public sealed record NewMail(MailKind Kind, string Key, string Recipient, string Subject, MailContent Content);

public sealed record OutgoingMail(Guid MessageKey, string Recipient, string Subject, MailContent Content);

/// <summary>A message in the queue, to be modified inside a unit of work.</summary>
public interface IQueuedMail
{
    MailKind Kind { get; }
    DateTime CreatedAt { get; }

    /// <summary>Fails if what is stored cannot be read.</summary>
    OutgoingMail Message { get; }
    string Recipient { get; }
    MailState State { get; }
    int Attempts { get; }

    void Suppress();

    void Succeed(DateTime now);

    /// <summary>Counts the attempt. The message waits for the given time, or is given up.</summary>
    void Fail(string problem, DateTime now, Func<int, DateTime, DateTime?> retryAt);

    void Retry(DateTime now);
}

public sealed record MailListItem(
    int Id, MailKind Kind, string Recipient, string Subject, MailState State, DateTime CreatedAt, DateTime? SentAt, DateTime? NextAttemptAt, int Attempts, string? LastError);

/// <param name="ByState">How many messages in each state.</param>
/// <param name="OldestPending">When the oldest one still waiting was created.</param>
/// <param name="Shown">The same with the test messages, as the page lists them.</param>
public sealed record QueueSummary(IReadOnlyDictionary<MailState, int> ByState, DateTime? OldestPending, IReadOnlyDictionary<MailState, int> Shown);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IOutbox
{
    /// <summary>Adds the messages whose key is new, and returns their keys.</summary>
    Task<IReadOnlySet<string>> AddAsync(IReadOnlyCollection<NewMail> messages, bool suppressed, DateTime now, CancellationToken cancellationToken);

    /// <summary>Those to send now: first the ones never tried, then the oldest. The test messages are never among them.</summary>
    Task<IReadOnlyList<int>> ListDueAsync(DateTime now, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string key, CancellationToken cancellationToken);

    Task<IQueuedMail?> LoadAsync(int id, CancellationToken cancellationToken);

    /// <summary>One just added in this unit of work.</summary>
    IQueuedMail Added(string key);

    Task<IReadOnlyList<int>> ListFailedAsync(CancellationToken cancellationToken);

    Task<PageOf<MailListItem>> SearchAsync(MailState? state, int page, CancellationToken cancellationToken);

    Task<QueueSummary> SummariseAsync(CancellationToken cancellationToken);
}

/// <param name="message">In Italian, for the administrator. Never a secret.</param>
/// <param name="permanent">Trying again would give the same answer.</param>
/// <param name="connectionLost">The other messages cannot leave either.</param>
public sealed class MailFailureException(string message, bool permanent = false, bool connectionLost = true) : Exception(message)
{
    public bool IsPermanent { get; } = permanent;
    public bool IsConnectionLost { get; } = connectionLost;
}

public interface IMailSession : IAsyncDisposable
{
    /// <exception cref="MailFailureException">The server has not accepted the message.</exception>
    Task SendAsync(OutgoingMail message, CancellationToken cancellationToken);
}

public interface IMailTransport
{
    /// <summary>Connects with the settings of this moment.</summary>
    /// <exception cref="MailFailureException">The server cannot be used.</exception>
    Task<IMailSession> OpenAsync(CancellationToken cancellationToken);
}

public sealed record DeliveryResult(int Sent, int NotSent, string? Problem);

/// <summary>
/// Sends what is waiting (brief §4). Each message leaves inside the transaction that records its result: maintenance and
/// the change of server wait for it, and what they find is always true. If the process dies between the answer of the
/// server and the commit, the message leaves again with the same identifier: the known limit of "at least once".
/// </summary>
public sealed class DeliverMail(
    ICaller caller, IUnitOfWork unitOfWork, IOutbox queue, IMailTransport transport, IPanelSettings settings, INoticeStore notices, TimeProvider time)
{
    public async Task<DeliveryResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.SendMail);
        var due = await queue.ListDueAsync(Now, cancellationToken);
        if (due.Count == 0)
        {
            return new DeliveryResult(0, 0, null);
        }

        if (!(await settings.ReadRulesAsync(cancellationToken)).Value.MailOn)
        {
            await ForEachAsync(due, SuppressAsync, cancellationToken);
            return new DeliveryResult(0, due.Count, null);
        }

        IMailSession session;
        try
        {
            session = await transport.OpenAsync(cancellationToken);
        }
        catch (MailFailureException error)
        {
            // Nobody can be reached: all of them wait, without asking one at a time.
            await ForEachAsync(
                due,
                (mail, _) =>
                {
                    Fail(mail, error);
                    return Task.CompletedTask;
                },
                cancellationToken);
            return new DeliveryResult(0, due.Count, error.Message);
        }

        await using (session)
        {
            var sent = 0;
            foreach (var id in due)
            {
                var (left, error) = await SendAsync(session, id, cancellationToken);
                sent += left ? 1 : 0;
                if (error?.IsConnectionLost == true)
                {
                    return new DeliveryResult(sent, due.Count - sent, error.Message); // The others keep their turn.
                }
            }

            return new DeliveryResult(sent, due.Count - sent, null);
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task<(bool Sent, MailFailureException? Failure)> SendAsync(IMailSession session, int id, CancellationToken cancellationToken)
    {
        var sent = false;
        MailFailureException? failure = null;
        await unitOfWork.RunAsync(
            Operation.SendMail,
            async token =>
            {
                if (await queue.LoadAsync(id, token) is not { State: MailState.Pending } mail)
                {
                    return;
                }

                // Asked for each message: whoever switches the mail off does not expect a long run to go on.
                if (!(await settings.ReadRulesAsync(token)).Value.MailOn)
                {
                    await SuppressAsync(mail, token);
                    return;
                }

                failure = await Sending.TryAsync(session, mail, token);
                if (failure is null)
                {
                    mail.Succeed(Now);
                    sent = true;
                }
                else
                {
                    Fail(mail, failure);
                }
            },
            cancellationToken);
        return (sent, failure);
    }

    /// <summary>The message reaches nobody, so its reminders do not count as sent: they come back once the mail is on (DEC-040).</summary>
    private async Task SuppressAsync(IQueuedMail mail, CancellationToken cancellationToken)
    {
        mail.Suppress();
        if (mail.Kind == MailKind.Reminder)
        {
            await notices.SuppressAsync(mail.CreatedAt, mail.Recipient, cancellationToken);
        }
    }

    private void Fail(IQueuedMail mail, MailFailureException error) =>
        mail.Fail(error.Message, Now, (attempts, first) => error.IsPermanent ? null : RetryRule.Next(attempts, first, Now));

    private Task ForEachAsync(IReadOnlyList<int> ids, Func<IQueuedMail, CancellationToken, Task> change, CancellationToken cancellationToken) => unitOfWork.RunAsync(
        Operation.SendMail,
        async token =>
        {
            foreach (var id in ids)
            {
                if (await queue.LoadAsync(id, token) is { State: MailState.Pending } mail)
                {
                    await change(mail, token);
                }
            }
        },
        cancellationToken);
}

internal static class Sending
{
    /// <summary>
    /// Whatever goes wrong with a message is a failure of that message: it is counted, it can be seen, and it never stops
    /// the ones behind it.
    /// </summary>
    public static async Task<MailFailureException?> TryAsync(IMailSession session, IQueuedMail mail, CancellationToken cancellationToken)
    {
        try
        {
            await session.SendAsync(mail.Message, cancellationToken);
            return null;
        }
        catch (MailFailureException error)
        {
            return error;
        }
#pragma warning disable CA1031 // See above. If the database is the problem, saving the result will say so.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return new MailFailureException("Questa mail non si può preparare: controlla indirizzo, mittente e aspetto.", connectionLost: false);
        }
    }
}

/// <summary>
/// A message sent at once to the address the administrator types, also with the mail switched off: it is how the server
/// is tried before switching it on (FR-034, FR-065).
/// </summary>
public sealed class SendTestMail(
    ICaller caller, IUnitOfWork unitOfWork, IOutbox queue, IMailTransport transport, IInstallationMonitor monitor, ISecurityEvents events, TimeProvider time)
{
    /// <summary>Returns the problem, or null if the server has accepted the message.</summary>
    public async Task<string?> ExecuteAsync(string? recipient, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var address = recipient?.Trim();
        if (!MailAddresses.IsValid(address))
        {
            throw new BusinessRuleException("Scrivi un indirizzo valido.");
        }

        if ((await monitor.GetAsync(cancellationToken)).MaintenanceOn)
        {
            throw new BusinessRuleException("Durante la manutenzione nessuna mail parte, nemmeno di prova.");
        }

        events.SettingChanged("Test mail", $"to {address}");
        // Connected before the transaction, for which maintenance and every other change of the installation wait.
        IMailSession? session = null;
        string? problem = null;
        try
        {
            session = await transport.OpenAsync(cancellationToken);
        }
        catch (MailFailureException error)
        {
            problem = error.Message;
        }

        try
        {
            await unitOfWork.RunAsync(
                Operation.Administer,
                async token =>
                {
                    var now = time.GetUtcNow().UtcDateTime;
                    var key = $"test:{Guid.NewGuid():N}";
                    var content = new MailContent("Mail di prova", ["Se leggi questo messaggio, il server di posta è configurato bene."], []);
                    await queue.AddAsync([new NewMail(MailKind.Test, key, address!, "Mail di prova", content)], suppressed: false, now, token);
                    var mail = queue.Added(key);
                    problem ??= (await Sending.TryAsync(session!, mail, token))?.Message;
                    if (problem is null)
                    {
                        mail.Succeed(now);
                    }
                    else
                    {
                        mail.Fail(problem, now, (_, _) => null); // The administrator is looking: no other attempts.
                    }
                },
                cancellationToken);
        }
        finally
        {
            if (session is not null)
            {
                await session.DisposeAsync();
            }
        }

        return problem;
    }
}

public sealed class ReadOutbox(ICaller caller, IOutbox queue)
{
    public Task<PageOf<MailListItem>> SearchAsync(MailState? state, int page, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return queue.SearchAsync(state, Math.Max(1, page), cancellationToken);
    }

    public Task<QueueSummary> SummariseAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return queue.SummariseAsync(cancellationToken);
    }
}

/// <summary>Puts back in the queue what had been given up.</summary>
public sealed class RetryFailedMail(ICaller caller, IUnitOfWork unitOfWork, IOutbox queue, IPanelSettings settings, TimeProvider time)
{
    /// <param name="id">One message, or null for all of them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<int> ExecuteAsync(int? id, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        if (!(await settings.ReadRulesAsync(cancellationToken)).Value.MailOn)
        {
            throw new BusinessRuleException("Le mail sono spente: accendile dalla pagina Regole, poi riprova.");
        }

        var count = 0;
        await unitOfWork.RunAsync(
            Operation.Administer,
            async token =>
            {
                foreach (var failed in (await queue.ListFailedAsync(token)).Where(f => id is null || f == id))
                {
                    if (await queue.LoadAsync(failed, token) is { State: MailState.Failed } mail)
                    {
                        mail.Retry(time.GetUtcNow().UtcDateTime);
                        count++;
                    }
                }
            },
            cancellationToken);
        return count;
    }
}
