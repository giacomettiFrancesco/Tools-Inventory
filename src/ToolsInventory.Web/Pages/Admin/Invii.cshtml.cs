using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class InviiModel(ReadOutbox outbox, RetryFailedMail retry) : PageModel
{
    public MailState? State { get; private set; }

    public QueueSummary Summary { get; private set; } = new(new Dictionary<MailState, int>(), null, new Dictionary<MailState, int>());

    public PageOf<MailListItem> Result { get; private set; } = new([], 0, 1, 1);

    public int? Retried { get; private set; }

    public string? Problem { get; private set; }

    public async Task<IActionResult> OnGetAsync(MailState? stato, int pagina, int? rimesse, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        Retried = rimesse;
        await LoadAsync(stato, pagina, cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest(); // An unreadable number must not mean "all of them".
        }

        try
        {
            return RedirectToPage(new { rimesse = await retry.ExecuteAsync(id, cancellationToken) });
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            await LoadAsync(MailState.Failed, 1, cancellationToken);
            return Page();
        }
    }

    public string? LinkTo(int page) => Url.Page(null, new { stato = State, pagina = page == 1 ? (int?)null : page });

    private async Task LoadAsync(MailState? state, int page, CancellationToken cancellationToken)
    {
        State = state;
        Summary = await outbox.SummariseAsync(cancellationToken);
        Result = await outbox.SearchAsync(state, page, cancellationToken);
    }
}
