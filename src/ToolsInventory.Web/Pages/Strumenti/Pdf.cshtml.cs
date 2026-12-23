using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application.Export;

namespace ToolsInventory.Web.Pages.Strumenti;

[EnableRateLimiting(WebApp.ExportPolicy)]
[RequestTimeout(WebApp.LongRequestPolicy)]
public sealed class PdfModel(ExportInstrumentCard card) : PageModel
{
    public IActionResult OnGet(int id) => RedirectToPage("/Strumenti/Scheda", new { id });

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken cancellationToken)
    {
        var file = FileResults.NewTemporaryFile();
        try
        {
            if (await card.ExecuteAsync(id, file, cancellationToken) is not { } document)
            {
                return NotFound();
            }

            var result = FileResults.Download(file, document);
            file = null;
            return result;
        }
        finally
        {
            if (file is not null)
            {
                await file.DisposeAsync();
            }
        }
    }
}
