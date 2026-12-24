using System.Globalization;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.Reminders;

namespace ToolsInventory.Application.Mail;

/// <summary>An instrument as the notices see it.</summary>
/// <param name="Id">Identifier.</param>
/// <param name="Code">Code.</param>
/// <param name="Description">Description.</param>
/// <param name="Location">Location.</param>
/// <param name="Status">Status today.</param>
/// <param name="DueDate">Due date.</param>
/// <param name="Responsible">Name of the responsible person, whatever the state of the account.</param>
/// <param name="HasActiveResponsible">Somebody with a working account answers for it.</param>
/// <param name="Address">Where to write to the responsible person. Null without an active one, or without an address.</param>
public sealed record NoticeItem(
    int Id, string Code, string Description, string Location, InstrumentStatus Status, DateOnly? DueDate, string? Responsible, bool HasActiveResponsible, string? Address);

/// <param name="InstrumentId">Instrument.</param>
/// <param name="DueDate">Due date.</param>
/// <param name="ThresholdDays">Threshold.</param>
/// <param name="Address">Who has been written to: the responsible person, or the first of the managers.</param>
public sealed record SentReminder(int InstrumentId, DateOnly DueDate, int ThresholdDays, string Address);

public interface INoticeStore
{
    /// <summary>Every instrument that has not been retired, ordered by due date, or only the given one.</summary>
    Task<IReadOnlyList<NoticeItem>> ListAsync(int? instrumentId, DateOnly today, CancellationToken cancellationToken);

    /// <summary>The highest threshold already used for each instrument and due date.</summary>
    /// <param name="oldest">Oldest due date of interest.</param>
    /// <param name="withSuppressed">Also those prepared while the mail was off.</param>
    /// <param name="now">Those prepared later than this do not count: the clock was ahead, and nobody would be reminded until then.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyDictionary<(int InstrumentId, DateOnly DueDate), int>> ListRemindersAsync(DateOnly oldest, bool withSuppressed, DateTime now, CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work. The reminders of a message that has been withheld reach nobody.</summary>
    /// <param name="preparedAt">When the message was prepared, together with its reminders.</param>
    /// <param name="recipient">Address of the message.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task SuppressAsync(DateTime preparedAt, string recipient, CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work.</summary>
    Task MarkAsync(IReadOnlyCollection<SentReminder> reminders, bool suppressed, DateTime now, CancellationToken cancellationToken);
}

/// <summary>
/// The daily reminders (FR-031): one message for each address, with the instruments that have reached a new threshold.
/// Without somebody to write to, they go to the managers.
/// </summary>
public sealed class SendReminders(
    ICaller caller, IUnitOfWork unitOfWork, INoticeStore store, IOutbox queue, IPanelSettings settings, IClock clock, TimeProvider time)
{
    /// <summary>Returns the number of messages prepared.</summary>
    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.SendMail);
        var added = 0;
        // Reminders and messages in the same transaction: either both exist or neither.
        await unitOfWork.RunAsync(Operation.SendMail, async token => added = await PrepareAsync(token), cancellationToken);
        return added;
    }

    private async Task<int> PrepareAsync(CancellationToken cancellationToken)
    {
        var rules = (await settings.ReadRulesAsync(cancellationToken)).Value;
        var today = clock.Today;
        var items = (await store.ListAsync(null, today, cancellationToken))
            .Where(i => i is { DueDate: not null, Status: InstrumentStatus.Expired or InstrumentStatus.DueSoon }).ToList();
        if (items.Count == 0)
        {
            return 0;
        }

        // What was prepared with the mail off has reached nobody: once it is on, it does not count as sent.
        var now = time.GetUtcNow().UtcDateTime;
        var sent = await store.ListRemindersAsync(items.Min(i => i.DueDate!.Value), withSuppressed: !rules.MailOn, now, cancellationToken);
        var letters = new Dictionary<string, Letter>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var due = item.DueDate!.Value;
            if (ReminderRule.LatestThreshold(due, today, rules.ReminderDaysBefore, rules.ReminderRepeatDays) is not { } threshold
                || (sent.TryGetValue((item.Id, due), out var last) && last >= threshold))
            {
                continue;
            }

            IReadOnlyList<string> addresses = item.Address is { } own ? [own] : rules.ManagerAddresses;
            foreach (var address in addresses)
            {
                if (!letters.TryGetValue(address, out var letter))
                {
                    letters.Add(address, letter = new Letter());
                }

                (item.Address is null ? letter.Orphans : letter.Own).Add(item);
                letter.Reminders.Add(new SentReminder(item.Id, due, threshold, addresses[0]));
            }
        }

        var keys = letters.ToDictionary(l => l.Key, l => string.Create(CultureInfo.InvariantCulture, $"reminder:{today:yyyy-MM-dd}:{l.Key.ToLowerInvariant()}"));
        var added = await queue.AddAsync(
            [.. letters.Select(l => new NewMail(MailKind.Reminder, keys[l.Key], l.Key, l.Value.Subject(), l.Value.Content()))], !rules.MailOn, now, cancellationToken);
        await store.MarkAsync(
            [.. letters.Where(l => added.Contains(keys[l.Key])).SelectMany(l => l.Value.Reminders).Distinct()], !rules.MailOn, now, cancellationToken);
        return added.Count;
    }

    private sealed class Letter
    {
        public List<NoticeItem> Own { get; } = [];
        public List<NoticeItem> Orphans { get; } = [];
        public List<SentReminder> Reminders { get; } = [];

        public string Subject()
        {
            var expired = Own.Concat(Orphans).Count(i => i.Status == InstrumentStatus.Expired);
            var soon = Own.Count + Orphans.Count - expired;
            return expired == 0 ? $"Tarature in scadenza: {soon}" : soon == 0 ? $"Tarature scadute: {expired}" : $"Tarature scadute: {expired}, in scadenza: {soon}";
        }

        public MailContent Content()
        {
            var tables = new List<MailTable>();
            Add("Scaduti", Own, InstrumentStatus.Expired, "/");
            Add("In scadenza", Own, InstrumentStatus.DueSoon, "/");
            Add("Scaduti, senza un responsabile a cui scrivere", Orphans, InstrumentStatus.Expired, Notice.PathOf(InstrumentStatus.Expired));
            Add("In scadenza, senza un responsabile a cui scrivere", Orphans, InstrumentStatus.DueSoon, Notice.PathOf(InstrumentStatus.DueSoon));
            return new MailContent("Tarature da fare", ["Questi strumenti hanno bisogno di una taratura."], tables);

            void Add(string title, List<NoticeItem> items, InstrumentStatus status, string path)
            {
                var found = items.Where(i => i.Status == status).ToList();
                if (found.Count > 0)
                {
                    tables.Add(Notice.Table(title, found, 500, path));
                }
            }
        }
    }
}

/// <summary>The summary for the managers (FR-032): once for each ISO week, from Monday, also when there is nothing to say.</summary>
public sealed class SendWeeklySummary(
    ICaller caller, IUnitOfWork unitOfWork, INoticeStore store, IOutbox queue, IPanelSettings settings, IClock clock, TimeProvider time)
{
    private const int RowsShown = 100;

    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.SendMail);
        var rules = (await settings.ReadRulesAsync(cancellationToken)).Value;
        var today = clock.Today;
        var day = today.ToDateTime(default);
        var week = string.Create(CultureInfo.InvariantCulture, $"summary:{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):00}:");
        var missing = new List<string>();
        foreach (var address in rules.ManagerAddresses)
        {
            if (!await queue.ExistsAsync(week + address.ToLowerInvariant(), cancellationToken))
            {
                missing.Add(address);
            }
        }

        if (missing.Count == 0)
        {
            return 0; // Asked at every run: the instruments are read only when there is something to prepare.
        }

        var content = Content(await store.ListAsync(null, today, cancellationToken));
        var added = 0;
        await unitOfWork.RunAsync(
            Operation.SendMail,
            async token => added = (await queue.AddAsync(
                [.. missing.Select(a => new NewMail(MailKind.WeeklySummary, week + a.ToLowerInvariant(), a, "Riepilogo settimanale delle tarature", content))],
                !rules.MailOn, time.GetUtcNow().UtcDateTime, token)).Count,
            cancellationToken);
        return added;
    }

    private static MailContent Content(IReadOnlyList<NoticeItem> items)
    {
        MailTable[] tables =
        [
            With("Scaduti", InstrumentStatus.Expired), With("In scadenza", InstrumentStatus.DueSoon),
            With("Non idonei", InstrumentStatus.NotSuitable), With("Da tarare", InstrumentStatus.ToBeCalibrated),
            Notice.Table("Senza responsabile attivo", [.. items.Where(i => !i.HasActiveResponsible)], RowsShown, Notice.WithoutActiveResponsible),
        ];
        return new MailContent(
            "Riepilogo settimanale",
            [tables.All(t => t.Total == 0) ? "Tutto a posto: nessuno strumento ha bisogno di attenzione." : "Ecco gli strumenti che hanno bisogno di attenzione."],
            tables);

        MailTable With(string title, InstrumentStatus status) => Notice.Table(title, [.. items.Where(i => i.Status == status)], RowsShown, Notice.PathOf(status));
    }
}

/// <summary>
/// Tells managers and responsible person that an instrument has become unsuitable (FR-033). Called inside the unit of
/// work that makes it so: the message exists only if the calibration does.
/// </summary>
public sealed class NotSuitableNotice(INoticeStore store, IOutbox queue, IPanelSettings settings, IClock clock, TimeProvider time)
{
    public async Task<bool> IsNotSuitableAsync(int instrumentId, CancellationToken cancellationToken) =>
        (await FindAsync(instrumentId, cancellationToken))?.Status == InstrumentStatus.NotSuitable;

    /// <summary>For the changes that are not a calibration: announces the instrument if the change has made it unsuitable.</summary>
    /// <param name="instrumentId">Instrument.</param>
    /// <param name="change">Changes the instrument and saves it, still inside the unit of work.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task AroundAsync(int instrumentId, Func<Task> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var already = await IsNotSuitableAsync(instrumentId, cancellationToken);
        await change();
        if (!already)
        {
            await PrepareAsync(instrumentId, $"change:{Guid.NewGuid():N}", cancellationToken);
        }
    }

    /// <param name="instrumentId">Instrument.</param>
    /// <param name="cause">What has happened, once: "calibration:12".</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task PrepareAsync(int instrumentId, string cause, CancellationToken cancellationToken)
    {
        // An older calibration, or an instrument out of service: the status has not changed and there is nothing to say.
        if (await FindAsync(instrumentId, cancellationToken) is not { Status: InstrumentStatus.NotSuitable } item)
        {
            return;
        }

        var rules = (await settings.ReadRulesAsync(cancellationToken)).Value;
        var content = new MailContent(
            "Strumento non idoneo",
            ["L'ultima taratura valida ha come decisione \"Non idoneo\": lo strumento non va usato finché non se ne registra una nuova con decisione \"Idoneo\"."],
            [Notice.Table("Strumento", [item], 1, $"/strumenti/{item.Id}")]);
        var addresses = rules.ManagerAddresses.Concat(item.Address is { } own ? [own] : []).Distinct(StringComparer.OrdinalIgnoreCase);
        await queue.AddAsync(
            [.. addresses.Select(a => new NewMail(MailKind.NotSuitable, $"not-suitable:{cause}:{a.ToLowerInvariant()}", a, $"Strumento non idoneo: {item.Code}", content))],
            !rules.MailOn, time.GetUtcNow().UtcDateTime, cancellationToken);
    }

    private async Task<NoticeItem?> FindAsync(int instrumentId, CancellationToken cancellationToken) =>
        (await store.ListAsync(instrumentId, clock.Today, cancellationToken)).SingleOrDefault();
}

internal static class Notice
{
    /// <summary>Like the section of the summary: retired instruments need nobody.</summary>
    public static string WithoutActiveResponsible { get; } = $"/strumenti?responsabile={InstrumentFilter.NobodyActive}"
        + string.Concat(Enum.GetValues<InstrumentStatus>().Where(s => s != InstrumentStatus.Retired).Select(s => $"&stato={s}"));

    public static string PathOf(InstrumentStatus status) => $"/strumenti?stato={status}&ordine=DueDate";

    public static MailTable Table(string title, IReadOnlyList<NoticeItem> items, int shown, string path) => new(
        title, [.. items.Take(shown).Select(i => new MailRow(i.Id, i.Code, i.Description, i.Location, i.DueDate, i.Responsible))], items.Count, path);
}
