using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Web.Pages.Admin;

/// <summary>Works without the database: nothing here may need it (FR-064).</summary>
[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class ConnessioneModel(IConnectionManager connections, TestConnection test, ChangeConnection change) : PageModel
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    [BindProperty]
    public string? Server { get; set; }

    [BindProperty]
    public string? Database { get; set; }

    public DatabaseTarget Current => connections.Current;

    public ConnectionTest? Result { get; private set; }

    public bool Restarting { get; private set; }

    public void OnGet() => (Server, Database) = (Current.Server, "");

    public async Task OnPostTestAsync(CancellationToken cancellationToken) => Result = await test.ExecuteAsync(Target, cancellationToken);

    public async Task OnPostChangeAsync(CancellationToken cancellationToken)
    {
        Result = await change.ExecuteAsync(Target, cancellationToken);
        Restarting = Result.Accepted;
    }

    public static string Local(DateTime? utc) => utc is null
        ? "nessuna"
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), Rome).ToString("dd/MM/yyyy HH:mm:ss", null);

    private DatabaseTarget Target => new(Server?.Trim() ?? "", Database?.Trim() ?? "");
}
