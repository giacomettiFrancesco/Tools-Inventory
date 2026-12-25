using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Mail;

public sealed class NoticeStore(InventoryDbContext db) : INoticeStore
{
    public async Task<IReadOnlyList<NoticeItem>> ListAsync(int? instrumentId, DateOnly today, CancellationToken cancellationToken)
    {
        var window = await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken);
        var items = await db.WithFacts()
            .Where(r => (instrumentId == null || r.Instrument.Id == instrumentId) && r.Instrument.Condition != InstrumentCondition.Retired)
            .Select(InstrumentQueries.WithStatus(today, window, (r, status, due) => new
            {
                Item = new NoticeItem(
                    r.Instrument.Id, r.Instrument.Code, r.Instrument.Description, r.LocationName, status, due,
                    r.ResponsibleName, r.ResponsibleState == AccountState.Enabled, r.ResponsibleState == AccountState.Enabled ? r.ResponsibleMail : null),
                r.Instrument.Condition,
                r.Instrument.ConditionSince,
                r.Instrument.ConditionNote,
                r.LoanTo,
                r.LoanReturn,
            }))
            .ToListAsync(cancellationToken);
        return
        [
            .. items.Select(i => i.Condition.IsAway() ? i.Item with { Location = Labels.Place(i.Item.Location, i.Condition, i.ConditionSince, i.LoanTo, i.LoanReturn, i.ConditionNote) } : i.Item)
                .Select(i => MailAddresses.IsValid(i.Address) ? i : i with { Address = null })
                .OrderBy(i => i.DueDate ?? DateOnly.MaxValue).ThenBy(i => i.Code, StringComparer.OrdinalIgnoreCase),
        ];
    }

    public async Task<IReadOnlyDictionary<(int InstrumentId, DateOnly DueDate), int>> ListRemindersAsync(
        DateOnly oldest, bool withSuppressed, DateTime now, CancellationToken cancellationToken) =>
        await db.RemindersSent.Where(r => r.DueDate >= oldest && (withSuppressed || !r.IsSuppressed) && r.PreparedAt <= now.AddSeconds(1)) // The column has whole seconds.
            .GroupBy(r => new { r.InstrumentId, r.DueDate }).Select(g => new { g.Key.InstrumentId, g.Key.DueDate, Last = g.Max(r => r.ThresholdDays) })
            .ToDictionaryAsync(r => (r.InstrumentId, r.DueDate), r => r.Last, cancellationToken);

    public async Task SuppressAsync(DateTime preparedAt, string recipient, CancellationToken cancellationToken)
    {
        foreach (var row in await db.RemindersSent.AsTracking().Where(r => r.PreparedAt == preparedAt && r.Address == recipient).ToListAsync(cancellationToken))
        {
            row.IsSuppressed = true;
        }
    }

    public async Task MarkAsync(IReadOnlyCollection<SentReminder> reminders, bool suppressed, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        if (reminders.Count == 0)
        {
            return;
        }

        // The same threshold may already be there, prepared while the mail was off or the clock ahead.
        var oldest = reminders.Min(r => r.DueDate);
        var known = await db.RemindersSent.AsTracking().Where(r => r.DueDate >= oldest && (r.IsSuppressed || r.PreparedAt > now.AddSeconds(1)))
            .ToDictionaryAsync(r => (r.InstrumentId, r.DueDate, r.ThresholdDays), cancellationToken);
        foreach (var reminder in reminders)
        {
            if (known.TryGetValue((reminder.InstrumentId, reminder.DueDate, reminder.ThresholdDays), out var row))
            {
                (row.IsSuppressed, row.PreparedAt, row.Address) = (suppressed, now, reminder.Address);
            }
            else
            {
                db.RemindersSent.Add(new ReminderSent
                {
                    InstrumentId = reminder.InstrumentId,
                    DueDate = reminder.DueDate,
                    ThresholdDays = reminder.ThresholdDays,
                    PreparedAt = now,
                    Address = reminder.Address,
                    IsSuppressed = suppressed,
                });
            }
        }
    }
}
