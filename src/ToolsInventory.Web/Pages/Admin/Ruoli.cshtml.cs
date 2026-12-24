using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Administration;

namespace ToolsInventory.Web.Pages.Admin;

[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class RuoliModel(ListRoleGroups list, SearchGroups search, SetRoleGroup set, MonitorOptions options) : PageModel
{
    public IReadOnlyList<RoleGroup> Roles { get; private set; } = [];

    public IReadOnlyList<DirectoryGroup>? Found { get; private set; }

    public AppRole? Role { get; private set; }

    public string? Text { get; private set; }

    public string? Problem { get; private set; }

    public string AdministratorsSid => options.AdministratorsGroupSid;

    public bool Saved { get; private set; }

    public async Task OnGetAsync([FromQuery] AppRole? role, [FromQuery] string? text, [FromQuery] bool salvato, CancellationToken cancellationToken)
    {
        (Role, Text, Saved) = (role, text, salvato);
        await TryAsync(async () => Found = text is null ? null : await search.ExecuteAsync(text, cancellationToken));
        Roles = await list.ExecuteAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostSetAsync(AppRole role, string? sid, CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(sid) ? Task.FromResult<IActionResult>(BadRequest()) : SaveAsync(role, sid, cancellationToken); // Only "Clear" removes a group.

    public Task<IActionResult> OnPostClearAsync(AppRole role, CancellationToken cancellationToken) => SaveAsync(role, null, cancellationToken);

    public static string Label(AppRole role) => role switch
    {
        AppRole.Reader => "Lettore",
        AppRole.Operator => "Operatore",
        AppRole.Manager => "Gestore",
        _ => "Amministratore",
    };

    public static string Description(AppRole role) => role switch
    {
        AppRole.Reader => "Consulta ed esporta",
        AppRole.Operator => "Come il Lettore, e registra le tarature",
        AppRole.Manager => "Come l'Operatore, e gestisce strumenti, responsabili, elenchi e annulli",
        _ => "Usa solo questo pannello, se non ha anche un altro ruolo",
    };

    private async Task<IActionResult> SaveAsync(AppRole role, string? sid, CancellationToken cancellationToken)
    {
        if (await TryAsync(() => set.ExecuteAsync(role, sid, cancellationToken)))
        {
            return RedirectToPage(new { salvato = true });
        }

        Roles = await list.ExecuteAsync(cancellationToken);
        return Page();
    }

    private async Task<bool> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }
        catch (DirectoryUnavailableException)
        {
            Problem = "Active Directory non risponde. I ruoli già assegnati continuano a valere.";
        }

        return false;
    }
}
