using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class AuditModel(SearchAudit search) : PageModel
{
    public AuditFilter Filter { get; private set; } = new(null, null, null, null, null);

    public PageOf<AuditRow> Result { get; private set; } = new([], 0, 1, 1);

    public string? Problem { get; private set; }

    public async Task OnGetAsync(
        DateOnly? from, DateOnly? to, string? actor, string? entity, string? entityId, int number, CancellationToken cancellationToken)
    {
        Filter = new AuditFilter(from, to, actor, entity, entityId);
        try
        {
            Result = await search.ExecuteAsync(Filter, number, cancellationToken);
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
        number,
    });
}
