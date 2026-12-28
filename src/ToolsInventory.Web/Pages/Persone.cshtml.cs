using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application.People;

namespace ToolsInventory.Web.Pages;

/// <summary>
/// The people offered while a name is being typed. The same search as on the pages, with the same permission and the same limit for each
/// user (SEC-14).
/// </summary>
[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class PersoneModel(SearchPeople search) : PageModel
{
    public async Task<IActionResult> OnGetAsync([FromQuery] string? persona, CancellationToken cancellationToken)
    {
        var found = await new PersonSearch("", []).RunAsync(search, persona ?? "", cancellationToken);
        return new JsonResult(new
        {
            people = (found.Found ?? []).Select(p => new { sid = p.Sid, name = p.DisplayName, detail = string.Join(' ', new[] { p.Department, p.Mail }.Where(d => !string.IsNullOrEmpty(d))) }),
            problem = found.Problem,
        });
    }
}
