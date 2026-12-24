using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Application;

public interface IClock
{
    /// <summary>Today in the business time zone (Europe/Rome).</summary>
    DateOnly Today { get; }
}

/// <summary>A person as read from the directory. No other attribute is read or stored (brief §5.5, DEC-003).</summary>
public sealed record DirectoryPerson(
    Guid ObjectGuid, string Sid, string DisplayName, string? Mail, string? Department, bool Enabled)
{
    public string DisplayName { get; init; } = DirectorySearch.Shorten(DisplayName);

    public string? Department { get; init; } = Department is null ? null : DirectorySearch.Shorten(Department);
}

public static class DirectorySearch
{
    public const int MinimumLength = 3;
    public const int MaximumResults = 20;

    /// <summary>Names are stored up to this length. Active Directory allows longer ones, and one of them must not stop everybody else.</summary>
    public const int NameMaximumLength = 200;

    public static string Shorten(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length <= NameMaximumLength ? name
            : name[..(char.IsHighSurrogate(name[NameMaximumLength - 1]) ? NameMaximumLength - 1 : NameMaximumLength)];
    }
}

public interface IPeopleDirectory
{
    /// <summary>
    /// Searches enabled people. Returns nothing under <see cref="DirectorySearch.MinimumLength"/> characters and
    /// at most <see cref="DirectorySearch.MaximumResults"/> people.
    /// </summary>
    Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken);

    Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken);

    /// <param name="login">DOMAIN\name, name, or name@domain.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<DirectoryPerson?> FindByLoginAsync(string login, CancellationToken cancellationToken);

    /// <summary>Those that still exist, disabled ones included.</summary>
    Task<IReadOnlyList<DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> objectGuids, CancellationToken cancellationToken);
}

public interface IDocumentStore
{
    /// <summary>Stores a document in the current transaction, streaming its content.</summary>
    Task AddAsync(CalibrationDocument document, Stream content, CancellationToken cancellationToken);

    /// <summary>Streams a document to <paramref name="destination"/>. Returns false when it does not exist.</summary>
    Task<bool> CopyToAsync(int calibrationId, int number, Stream destination, CancellationToken cancellationToken);
}
