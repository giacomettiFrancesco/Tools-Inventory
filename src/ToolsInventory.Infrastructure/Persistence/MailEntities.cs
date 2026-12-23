using ToolsInventory.Application.Mail;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>A message for one address. The queue is its own log: its changes do not go into the audit.</summary>
public sealed class OutboxMail
{
    public int Id { get; init; }
    public MailKind Kind { get; init; }
    public required string DedupKey { get; init; }
    public required string Recipient { get; init; }
    public required string Subject { get; init; }

    /// <summary>JSON of <see cref="MailContent"/>.</summary>
    public required string Content { get; init; }

    /// <summary>The same at every attempt: a receiver can recognise a message sent twice.</summary>
    public Guid MessageKey { get; init; }
    public MailState State { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime? FirstAttemptAt { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public DateTime? SentAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>A threshold already used for an instrument and a due date.</summary>
public sealed class ReminderSent
{
    public int InstrumentId { get; init; }
    public DateOnly DueDate { get; init; }
    public int ThresholdDays { get; init; }
    public DateTime PreparedAt { get; set; }

    /// <summary>Who has been written to: the responsible person, or the first of the managers.</summary>
    public required string Address { get; set; }

    /// <summary>Prepared while the mail was off: it has reached nobody.</summary>
    public bool IsSuppressed { get; set; }
}

/// <summary>A key for the password of the mail server, always encrypted (SEC-17).</summary>
public sealed class DataProtectionKey
{
    public int Id { get; init; }
    public required string FriendlyName { get; init; }
    public required string Xml { get; init; }
    public DateTime CreatedAt { get; init; }
}
