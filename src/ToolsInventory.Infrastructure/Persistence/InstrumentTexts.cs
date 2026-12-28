using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// Reads the texts of every instrument and lets <see cref="TextSearch"/> say which ones fit. SQL Server knows neither plurals nor slips
/// of the finger, and any search inside a text reads the whole table anyway (DEC-007): it is measured in the same way.
/// </summary>
internal sealed class InstrumentTexts(InventoryDbContext db)
{
    /// <summary>A page asks for the same text several times: list, totals, months, messages. It lives as long as one request.</summary>
    private readonly Dictionary<string, SearchReading> _read = [];

    public async Task<SearchReading> ReadAsync(string text, CancellationToken cancellationToken)
    {
        if (_read.TryGetValue(text, out var known))
        {
            return known;
        }

        // Without the calibrations: they are most of the data, and say nothing here. The names, few and always the same, are put beside here.
        var types = await db.InstrumentTypes.ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);
        var departments = await db.Departments.ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var locations = await db.Locations.ToDictionaryAsync(l => l.Id, l => l.Name, cancellationToken);
        var people = await db.People.ToDictionaryAsync(p => p.Id, p => p.DisplayName, cancellationToken);
        var responsible = await db.Assignments.Where(a => a.EndedAt == null).ToDictionaryAsync(a => a.InstrumentId, a => a.PersonId, cancellationToken);
        var rows = await db.Instruments.Select(i => new
        {
            i.Id,
            i.Code,
            i.Description,
            i.TypeId,
            i.Serial,
            i.Manufacturer,
            i.Model,
            i.Range,
            i.DepartmentId,
            i.LocationId,
            LoanTo = i.Condition == InstrumentCondition.OnLoan ? i.LoanTo : null,
        }).ToListAsync(cancellationToken);
        // Between one reading and the next somebody may have added a name: then it is not found by it, until the next search.
        return _read[text] = TextSearch.Read(text, [.. rows.Select(r => new SearchedInstrument(
            r.Id, r.Code, r.Description, types.GetValueOrDefault(r.TypeId, ""),
            [r.Serial, r.Manufacturer, r.Model, r.Range, departments.GetValueOrDefault(r.DepartmentId), locations.GetValueOrDefault(r.LocationId),
                responsible.TryGetValue(r.Id, out var person) ? people.GetValueOrDefault(person) : null, r.LoanTo]))]);
    }
}

internal static class InstrumentTextQueries
{
    /// <summary>The same for lists, schedule and exports: what is on a page is what goes in its file.</summary>
    public static IQueryable<InstrumentRow> Search(
        this IQueryable<InstrumentRow> query, SearchReading reading, DateOnly today, Expression<Func<InstrumentRow, InstrumentStatus>> status)
    {
        if (reading.Scores is { } scores)
        {
            // As one parameter, however many they are.
            int[] ids = [.. scores.Keys];
            query = query.Where(r => EF.Parameter(ids).Contains(r.Instrument.Id));
        }

        if (reading.Statuses.Count > 0)
        {
            var statuses = reading.Statuses;
            query = query.Where(ParameterSwap.Compose(status, s => statuses.Contains(s)));
        }

        if (reading.Conditions.Count > 0)
        {
            var conditions = reading.Conditions;
            query = query.Where(r => conditions.Contains(r.Instrument.Condition));
        }

        if (reading.LateLoans)
        {
            query = query.Where(ParameterSwap.Compose((InstrumentRow r) => r.Instrument, Loan.Late(today)));
        }

        return reading.WithoutResponsible ? query.Where(r => r.ResponsibleId == null) : query;
    }
}
