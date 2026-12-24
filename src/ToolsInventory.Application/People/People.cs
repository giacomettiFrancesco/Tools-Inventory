using ToolsInventory.Application.Security;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Application.People;

public sealed record ResponsibleSummary(int PersonId, string Sid, string Name, AccountState State, int Instruments);

/// <summary>A period of responsibility. <see cref="Name"/> is the name of that time.</summary>
public sealed record AssignmentPeriod(string Name, DateTime StartedAt, DateTime? EndedAt, string AssignedBy);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IPeopleStore
{
    /// <summary>People who answer for at least one instrument now.</summary>
    Task<IReadOnlyList<ResponsibleSummary>> ListResponsibleAsync(CancellationToken cancellationToken);

    /// <summary>Also of who no longer answers for anything. Null if never known.</summary>
    Task<string?> NameOfAsync(int personId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AssignmentPeriod>> ReadHistoryAsync(int instrumentId, CancellationToken cancellationToken);

    /// <summary>Copies the person from the directory, or updates the copy, and returns its identifier.</summary>
    Task<int> KeepAsync(DirectoryPerson person, CancellationToken cancellationToken);

    /// <summary>
    /// Closes the open periods of the instruments and opens the new ones at the same instant, so the history has neither
    /// gaps nor overlaps (FR-011). Without a person the instruments stay without a responsible.
    /// </summary>
    Task AssignAsync(IReadOnlyCollection<int> instrumentIds, int? personId, string? personName, string assignedBy, DateTime now, CancellationToken cancellationToken);

    Task<bool> InstrumentExistsAsync(int instrumentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<int>> InstrumentsOfAsync(int personId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ListKnownAsync(CancellationToken cancellationToken);

    /// <summary>Everybody, to be modified.</summary>
    Task<IReadOnlyList<Person>> LoadAllAsync(CancellationToken cancellationToken);
}

public sealed class SearchPeople(ICaller caller, IPeopleDirectory directory)
{
    public Task<IReadOnlyList<DirectoryPerson>> ExecuteAsync(string? text, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var clean = text?.Trim() ?? "";
        return clean.Length < DirectorySearch.MinimumLength
            ? throw new BusinessRuleException($"Scrivi almeno {DirectorySearch.MinimumLength} caratteri.")
            : directory.SearchAsync(clean, cancellationToken);
    }

    /// <summary>The person chosen in a search, asked again to the directory. Null if the account no longer works.</summary>
    public async Task<DirectoryPerson?> OneAsync(string sid, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        return await directory.FindBySidAsync(sid, cancellationToken) is { Enabled: true } person ? person : null;
    }
}

public sealed class ReadAssignments(ICaller caller, IPeopleStore store)
{
    public Task<IReadOnlyList<AssignmentPeriod>> HistoryAsync(int instrumentId, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.ReadHistoryAsync(instrumentId, cancellationToken);
    }

    public Task<IReadOnlyList<ResponsibleSummary>> ResponsibleAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.ListResponsibleAsync(cancellationToken);
    }

    public Task<string?> NameAsync(int personId, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.NameOfAsync(personId, cancellationToken);
    }
}

public sealed class AssignResponsible(ICaller caller, IUnitOfWork unitOfWork, IPeopleStore store, IPeopleDirectory directory, TimeProvider time)
{
    private const string Meanwhile = "Qualcun altro ha appena cambiato il responsabile. Ricarica la pagina e controlla.";

    /// <param name="instrumentId">Instrument.</param>
    /// <param name="sid">Person chosen among the results of the search, or null for nobody.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task OneAsync(int instrumentId, string? sid, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var person = sid is null ? null : await FindAsync(sid, cancellationToken);
        await RunAsync(async (now, token) =>
        {
            if (!await store.InstrumentExistsAsync(instrumentId, token))
            {
                throw new BusinessRuleException("Lo strumento non esiste.");
            }

            int? personId = person is null ? null : await store.KeepAsync(person, token);
            await store.AssignAsync([instrumentId], personId, person?.DisplayName, caller.Name, now, token);
        }, cancellationToken);
    }

    /// <summary>Moves every instrument of a person to another one: all or none (FR-012).</summary>
    /// <param name="fromPersonId">Who has them now.</param>
    /// <param name="sid">Who will have them.</param>
    /// <param name="expected">How many the user has seen and confirmed. Null does not check.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many, and who has them now.</returns>
    public async Task<(int Count, int PersonId)> AllAsync(int fromPersonId, string sid, int? expected, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var person = await FindAsync(sid, cancellationToken);
        var (count, personId) = (0, 0);
        await RunAsync(async (now, token) =>
        {
            personId = await store.KeepAsync(person, token);
            if (personId == fromPersonId)
            {
                throw new BusinessRuleException("La persona di partenza e quella di arrivo sono la stessa.");
            }

            var instruments = await store.InstrumentsOfAsync(fromPersonId, token);
            if (instruments.Count == 0)
            {
                throw new BusinessRuleException("Questa persona non ha strumenti assegnati.");
            }

            if (expected is not null && instruments.Count != expected)
            {
                // What moves can no longer be told from what the other person already had: the number must be the confirmed one.
                throw new BusinessRuleException($"Nel frattempo gli strumenti sono diventati {instruments.Count}: controlla e conferma di nuovo.");
            }

            await store.AssignAsync(instruments, personId, person.DisplayName, caller.Name, now, token);
            count = instruments.Count;
        }, cancellationToken);
        return (count, personId);
    }

    private async Task<DirectoryPerson> FindAsync(string sid, CancellationToken cancellationToken)
    {
        // Asked again to the directory: what comes from the browser is only an identifier.
        var person = await directory.FindBySidAsync(sid, cancellationToken);
        return person is { Enabled: true }
            ? person
            : throw new BusinessRuleException("Questa persona non esiste più in Active Directory o il suo account è disabilitato.");
    }

    private async Task RunAsync(Func<DateTime, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.RunAsync(Operation.ManageInstruments, token => work(time.GetUtcNow().UtcDateTime, token), cancellationToken);
        }
        catch (Exception error) when (error is DuplicateValueException or ConcurrentChangeException)
        {
            throw new BusinessRuleException(Meanwhile);
        }
    }
}

public sealed record AlignmentResult(int Checked, int Changed);

/// <summary>Daily alignment of the copied people with the directory (FR-014). Run by the jobs, not by a person.</summary>
public sealed class AlignPeople(ICaller caller, IUnitOfWork unitOfWork, IPeopleStore store, IPeopleDirectory directory)
{
    /// <summary>From this number on, nobody found means a fault of the search and not that everybody has left.</summary>
    private const int TooManyToLeaveTogether = 5;

    public async Task<AlignmentResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.AlignPeople);
        var known = await store.ListKnownAsync(cancellationToken);
        if (known.Count == 0)
        {
            return new AlignmentResult(0, 0);
        }

        // Before the transaction: a slow directory must not hold locks.
        var found = (await directory.FindAsync(known, cancellationToken)).ToDictionary(p => p.ObjectGuid);
        if (found.Count == 0 && known.Count >= TooManyToLeaveTogether)
        {
            throw new DirectoryUnavailableException("The directory does not know any of the stored people: nothing has been changed.");
        }

        var asked = known.ToHashSet();
        var changed = 0;
        await unitOfWork.RunAsync(
            Operation.AlignPeople,
            async token =>
            {
                foreach (var person in (await store.LoadAllAsync(token)).Where(p => asked.Contains(p.ObjectGuid)))
                {
                    changed += Align(person, found.GetValueOrDefault(person.ObjectGuid)) ? 1 : 0;
                }
            },
            cancellationToken);
        return new AlignmentResult(known.Count, changed);
    }
    // The history of the assignments keeps the name of that time: it is never touched here.
    private static bool Align(Person person, DirectoryPerson? current)
    {
        var state = current is null ? AccountState.Missing : current.Enabled ? AccountState.Enabled : AccountState.Disabled;
        var before = (person.DisplayName, person.Mail, person.Department, person.Sid, person.AccountState);
        person.AccountState = state;
        if (current is not null)
        {
            (person.DisplayName, person.Mail, person.Department, person.Sid) = (current.DisplayName, current.Mail, current.Department, current.Sid);
        }

        return before != (person.DisplayName, person.Mail, person.Department, person.Sid, person.AccountState);
    }
}
