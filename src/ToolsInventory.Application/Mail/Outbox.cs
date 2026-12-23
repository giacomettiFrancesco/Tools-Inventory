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
    OutgoingMail Message { get; }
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
public sealed record QueueSummary(IReadOnlyDictionary<MailState, int> ByState, DateTime? OldestPending);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IOutbox
{
    /// <summary>Adds the messages whose key is new, and returns their keys.</summary>
    Task<IReadOnlySet<string>> AddAsync(IReadOnlyCollection<NewMail> messages, bool suppressed, DateTime now, CancellationToken cancellationToken);

    /// <summary>Those to send now, the oldest first. The test messages are never among them.</summary>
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
public sealed class DeliverMail(ICaller caller, IUnitOfWork unitOfWork, IOutbox queue, IMailTransport transport, IPanelSettings settings, TimeProvider time)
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
            await ForEachAsync(due, mail => mail.Suppress(), cancellationToken);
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
            await ForEachAsync(due, mail => Fail(mail, error), cancellationToken);
            return new DeliveryResult(0, due.Count, error.Message);
        }

        await using (session)
        {
            var sent = 0;
            foreach (var id in due)
            {
                if (await SendAsync(session, id, cancellationToken) is not { } error)
                {
                    sent++;
                }
                else if (error.IsConnectionLost)
                {
                    return new DeliveryResult(sent, due.Count - sent, error.Message); // The others keep their turn.
                }
            }

            return new DeliveryResult(sent, due.Count - sent, null);
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task<MailFailureException?> SendAsync(IMailSession session, int id, CancellationToken cancellationToken)
    {
        MailFailureException? failure = null;
        await unitOfWork.RunAsync(
            Operation.SendMail,
            async token =>
            {
                if (await queue.LoadAsync(id, token) is not { State: MailState.Pending } mail)
                {
                    return;
                }

                try
                {
                    await session.SendAsync(mail.Message, token);
                    mail.Succeed(Now);
                }
                catch (MailFailureException error)
                {
                    failure = error;
                    Fail(mail, error);
                }
            },
            cancellationToken);
        return failure;
    }

    private void Fail(IQueuedMail mail, MailFailureException error) =>
        mail.Fail(error.Message, Now, (attempts, first) => error.IsPermanent ? null : RetryRule.Next(attempts, first, Now));

    private Task ForEachAsync(IReadOnlyList<int> ids, Action<IQueuedMail> change, CancellationToken cancellationToken) => unitOfWork.RunAsync(
        Operation.SendMail,
        async token =>
        {
            foreach (var id in ids)
            {
                if (await queue.LoadAsync(id, token) is { State: MailState.Pending } mail)
                {
                    change(mail);
                }
            }
        },
        cancellationToken);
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
        string? problem = null;
        await unitOfWork.RunAsync(
            Operation.Administer,
            async token =>
            {
                var now = time.GetUtcNow().UtcDateTime;
                var key = $"test:{Guid.NewGuid():N}";
                var content = new MailContent("Mail di prova", ["Se leggi questo messaggio, il server di posta è configurato bene."], []);
                await queue.AddAsync([new NewMail(MailKind.Test, key, address!, "Mail di prova", content)], suppressed: false, now, token);
                var mail = queue.Added(key);
                try
                {
                    await using var session = await transport.OpenAsync(token);
                    await session.SendAsync(mail.Message, token);
                    mail.Succeed(now);
                }
                catch (MailFailureException error)
                {
                    problem = error.Message;
                    mail.Fail(problem, now, (_, _) => null); // The administrator is looking: no other attempts.
                }
            },
            cancellationToken);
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
