using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Mail;

public sealed class Outbox(InventoryDbContext db) : IOutbox
{
    public const int PageSize = 50;

    /// <summary>For one run: the others wait for the next one, a quarter of an hour later.</summary>
    private const int MaximumForRun = 500;

    /// <summary>No attempt is ever put off for so long (RetryRule): a later one was decided while the clock was ahead.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(5);
    private const int ErrorMaximumLength = 500;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public async Task<IReadOnlySet<string>> AddAsync(IReadOnlyCollection<NewMail> messages, bool suppressed, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var keys = messages.Select(m => m.Key).ToList();
        var known = await db.OutboxMails.Where(m => keys.Contains(m.DedupKey)).Select(m => m.DedupKey).ToListAsync(cancellationToken);
        var added = new HashSet<string>();
        foreach (var mail in messages.Where(m => !known.Contains(m.Key, StringComparer.OrdinalIgnoreCase)))
        {
            db.OutboxMails.Add(new OutboxMail
            {
                Kind = mail.Kind,
                DedupKey = mail.Key,
                Recipient = mail.Recipient,
                Subject = mail.Subject,
                Content = JsonSerializer.Serialize(mail.Content, Json),
                MessageKey = Guid.NewGuid(),
                State = suppressed ? MailState.Suppressed : MailState.Pending,
                CreatedAt = now,
                NextAttemptAt = suppressed ? null : now,
            });
            added.Add(mail.Key);
        }

        return added;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) => db.OutboxMails.AnyAsync(m => m.DedupKey == key, cancellationToken);

    public async Task<IReadOnlyList<int>> ListDueAsync(DateTime now, CancellationToken cancellationToken) =>
        // The column has whole seconds and SQL Server rounds up: what was prepared a moment ago would wait for the next run.
        // A message that has already failed goes last: if it is the one that breaks the connection, the others leave first.
        await db.OutboxMails.Where(m => m.State == MailState.Pending && m.Kind != MailKind.Test && (m.NextAttemptAt <= now.AddSeconds(1) || m.NextAttemptAt > now + LongestWait))
            .OrderBy(m => m.Attempts).ThenBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => m.Id).Take(MaximumForRun).ToListAsync(cancellationToken);

    public async Task<IQueuedMail?> LoadAsync(int id, CancellationToken cancellationToken) =>
        await db.OutboxMails.AsTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken) is { } row ? new Queued(row) : null;

    /// <summary>Also one just added and not yet saved.</summary>
    public IQueuedMail Added(string key) => new Queued(db.OutboxMails.Local.Single(m => m.DedupKey == key));

    public async Task<IReadOnlyList<int>> ListFailedAsync(CancellationToken cancellationToken) =>
        await db.OutboxMails.Where(m => m.State == MailState.Failed && m.Kind != MailKind.Test).Select(m => m.Id).ToListAsync(cancellationToken);

    public async Task<PageOf<MailListItem>> SearchAsync(MailState? state, int page, CancellationToken cancellationToken)
    {
        var query = db.OutboxMails.Where(m => state == null || m.State == state);
        var total = await query.CountAsync(cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var items = await query.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Skip((number - 1) * PageSize).Take(PageSize)
            .Select(m => new MailListItem(m.Id, m.Kind, m.Recipient, m.Subject, m.State, m.CreatedAt, m.SentAt, m.NextAttemptAt, m.Attempts, m.LastError))
            .ToListAsync(cancellationToken);
        return new PageOf<MailListItem>(items, total, number, PageSize);
    }

    public Task<QueueSummary> SummariseAsync(CancellationToken cancellationToken) => SummariseAsync(db, cancellationToken);

    internal static async Task<QueueSummary> SummariseAsync(InventoryDbContext db, CancellationToken cancellationToken)
    {
        var groups = await db.OutboxMails.GroupBy(m => new { m.State, IsTest = m.Kind == MailKind.Test })
            .Select(g => new { g.Key.State, g.Key.IsTest, Count = g.Count(), Oldest = g.Min(m => m.CreatedAt) }).ToListAsync(cancellationToken);
        // A failed test has been seen by whoever made it: it is not a message that somebody is missing.
        var real = groups.Where(g => !g.IsTest).ToList();
        return new QueueSummary(
            real.ToDictionary(g => g.State, g => g.Count), real.SingleOrDefault(g => g.State == MailState.Pending)?.Oldest,
            groups.GroupBy(g => g.State).ToDictionary(g => g.Key, g => g.Sum(s => s.Count)));
    }

    private sealed class Queued(OutboxMail row) : IQueuedMail
    {
        public OutgoingMail Message => new(
            row.MessageKey, row.Recipient, row.Subject, JsonSerializer.Deserialize<MailContent>(row.Content, Json) ?? throw new InvalidDataException($"The message {row.Id} is empty."));

        public MailKind Kind => row.Kind;

        public DateTime CreatedAt => row.CreatedAt;

        public string Recipient => row.Recipient;

        public MailState State => row.State;

        public int Attempts => row.Attempts;

        public void Suppress() => (row.State, row.NextAttemptAt) = (MailState.Suppressed, null);

        public void Succeed(DateTime now)
        {
            Attempt(now);
            (row.State, row.SentAt, row.NextAttemptAt, row.LastError) = (MailState.Sent, now, null, null);
        }

        public void Fail(string problem, DateTime now, Func<int, DateTime, DateTime?> retryAt)
        {
            Attempt(now);
            row.LastError = problem.Length <= ErrorMaximumLength ? problem : problem[..ErrorMaximumLength];
            row.NextAttemptAt = retryAt(row.Attempts, row.FirstAttemptAt!.Value);
            row.State = row.NextAttemptAt is null ? MailState.Failed : MailState.Pending;
        }

        public void Retry(DateTime now) =>
            (row.State, row.Attempts, row.FirstAttemptAt, row.NextAttemptAt) = (MailState.Pending, 0, null, now);

        private void Attempt(DateTime now)
        {
            row.Attempts++;
            row.FirstAttemptAt ??= now;
        }
    }
}
