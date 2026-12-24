using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class PeopleStore(InventoryDbContext db) : IPeopleStore
{
    public async Task<IReadOnlyList<ResponsibleSummary>> ListResponsibleAsync(CancellationToken cancellationToken) =>
        await db.People.Where(p => db.Assignments.Any(a => a.PersonId == p.Id && a.EndedAt == null)).OrderBy(p => p.DisplayName)
            .Select(p => new ResponsibleSummary(p.Id, p.Sid, p.DisplayName, p.AccountState, db.Assignments.Count(a => a.PersonId == p.Id && a.EndedAt == null)))
            .ToListAsync(cancellationToken);

    public Task<string?> NameOfAsync(int personId, CancellationToken cancellationToken) =>
        db.People.Where(p => p.Id == personId).Select(p => (string?)p.DisplayName).SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<AssignmentPeriod>> ReadHistoryAsync(int instrumentId, CancellationToken cancellationToken) =>
        await db.Assignments.Where(a => a.InstrumentId == instrumentId).OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id)
            .Select(a => new AssignmentPeriod(a.PersonNameSnapshot, a.StartedAt, a.EndedAt, a.AssignedBy)).ToListAsync(cancellationToken);

    public async Task<int> KeepAsync(DirectoryPerson person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);
        var stored = await db.People.AsTracking().SingleOrDefaultAsync(p => p.ObjectGuid == person.ObjectGuid, cancellationToken);
        if (stored is null)
        {
            stored = new Person { ObjectGuid = person.ObjectGuid, Sid = person.Sid, DisplayName = person.DisplayName };
            db.People.Add(stored);
        }

        (stored.Sid, stored.DisplayName, stored.Mail, stored.Department) = (person.Sid, person.DisplayName, person.Mail, person.Department);
        stored.AccountState = person.Enabled ? AccountState.Enabled : AccountState.Disabled;
        await db.SaveChangesAsync(cancellationToken);
        return stored.Id;
    }

    public async Task AssignAsync(
        IReadOnlyCollection<int> instrumentIds, int? personId, string? personName, string assignedBy, DateTime now, CancellationToken cancellationToken)
    {
        var open = await db.Assignments.AsTracking().Where(a => instrumentIds.Contains(a.InstrumentId) && a.EndedAt == null).ToListAsync(cancellationToken);
        var unchanged = open.Where(a => a.PersonId == personId).Select(a => a.InstrumentId).ToHashSet();
        foreach (var assignment in open.Where(a => !unchanged.Contains(a.InstrumentId)))
        {
            assignment.EndedAt = now;
        }

        // First the closed periods: the database allows only one open period for each instrument.
        await db.SaveChangesAsync(cancellationToken);
        if (personId is null)
        {
            return;
        }

        db.Assignments.AddRange(instrumentIds.Where(id => !unchanged.Contains(id)).Select(id => new Assignment
        {
            InstrumentId = id,
            PersonId = personId.Value,
            PersonNameSnapshot = personName!,
            StartedAt = now,
            AssignedBy = assignedBy,
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<bool> InstrumentExistsAsync(int instrumentId, CancellationToken cancellationToken) =>
        db.Instruments.AnyAsync(i => i.Id == instrumentId, cancellationToken);

    public async Task<IReadOnlyList<int>> InstrumentsOfAsync(int personId, CancellationToken cancellationToken) =>
        await db.Assignments.Where(a => a.PersonId == personId && a.EndedAt == null).Select(a => a.InstrumentId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListKnownAsync(CancellationToken cancellationToken) =>
        await db.People.Select(p => p.ObjectGuid).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Person>> LoadAllAsync(CancellationToken cancellationToken) =>
        await db.People.AsTracking().ToListAsync(cancellationToken);
}
