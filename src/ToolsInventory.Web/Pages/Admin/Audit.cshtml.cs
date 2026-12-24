using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class AuditModel(SearchAudit search, ICaller caller) : PageModel
{
    public AuditFilter Filter { get; private set; } = new(null, null, null, null, null);

    public PageOf<AuditRow> Result { get; private set; } = new([], 0, 1, 1);

    public AuditNames Names { get; private set; } = new();

    /// <summary>The instrument that has been found by its code.</summary>
    public AuditInstrument? Instrument { get; private set; }

    /// <summary>An administrator without other roles may not open the card.</summary>
    public bool MayOpenCards => Permissions.Allows(caller.Roles, Operation.ViewInstruments);

    /// <summary>The filters in use, for who reads the page on paper.</summary>
    public string InWords => string.Join("; ", new[]
    {
        Instrument is { } found ? $"strumento {found.Code}" : string.IsNullOrWhiteSpace(Filter.Instrument) ? null : $"strumento {Filter.Instrument.Trim()}",
        Filter.From is { } from ? $"dal {Display.Date(from)}" : null, Filter.To is { } to ? $"al {Display.Date(to)}" : null,
        string.IsNullOrWhiteSpace(Filter.Actor) ? null : $"autore {Filter.Actor.Trim()}",
        string.IsNullOrWhiteSpace(Filter.Entity) ? null : $"oggetto {AuditText.Objects.FirstOrDefault(o => o.Name == Filter.Entity).Label ?? Filter.Entity}",
        string.IsNullOrWhiteSpace(Filter.EntityId) || (Instrument is not null && string.IsNullOrWhiteSpace(Filter.Instrument)) ? null : $"numero interno {Filter.EntityId.Trim()}",
    }.OfType<string>());

    public string? Problem { get; private set; }

    public async Task OnGetAsync(
        DateOnly? from, DateOnly? to, string? actor, string? entity, string? entityId, string? strumento, int number, CancellationToken cancellationToken)
    {
        Filter = new AuditFilter(from, to, actor, entity, entityId, strumento);
        try
        {
            (Result, Names, Instrument) = await search.ExecuteAsync(Filter, number, cancellationToken);
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }
    }

    public string? LinkTo(int number) => Url.Page(null, new
    {
        from = Filter.From?.ToString("yyyy-MM-dd", null),
        to = Filter.To?.ToString("yyyy-MM-dd", null),
        actor = Filter.Actor,
        entity = Filter.Entity,
        entityId = Filter.EntityId,
        strumento = Filter.Instrument,
        number,
    });
}
