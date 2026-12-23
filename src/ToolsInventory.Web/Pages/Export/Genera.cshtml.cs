using System.Globalization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;

namespace ToolsInventory.Web.Pages.Export;

/// <summary>Answers with the file, or with the reason why there is none. A POST, because every export is written in the audit.</summary>
[EnableRateLimiting(WebApp.ExportPolicy)]
[RequestTimeout(WebApp.LongRequestPolicy)]
[RequestSizeLimit(MaximumRequest)]
public sealed class GeneraModel(GenerateExport generate) : PageModel
{
    // The identifiers of a hundred thousand rows chosen by hand.
    private const int MaximumRequest = 2 * 1024 * 1024;

    public string Problem { get; private set; } = "";

    public ExportDefinition Definition { get; private set; } = new();

    /// <summary>The same export in Excel, when only the format was wrong.</summary>
    public bool OffersExcel { get; private set; }

    public string? Rows { get; private set; }

    public IActionResult OnGet() => LocalRedirect("/export");

    public async Task<IActionResult> OnPostAsync(ExportFormat formato, string? documento, string? righe, CancellationToken cancellationToken)
    {
        var file = FileResults.NewTemporaryFile();
        try
        {
            if (!ModelState.IsValid)
            {
                throw new InvalidExportException("Unknown format.");
            }

            Definition = ExportPresets.Apply(documento, ExportQuery.Read(Request.Form));
            Rows = righe;
            var document = await generate.ExecuteAsync(Definition, Identifiers(righe), formato, file, cancellationToken);
            var result = FileResults.Download(file, document);
            file = null;
            return result;
        }
        catch (InvalidExportException)
        {
            return BadRequest();
        }
        catch (FormatLimitException error)
        {
            (Problem, OffersExcel) = (error.Message, true);
            return Page();
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            return Page();
        }
        finally
        {
            if (file is not null)
            {
                await file.DisposeAsync();
            }
        }
    }

    private static List<int>? Identifiers(string? rows) => string.IsNullOrEmpty(rows)
        ? null
        : [.. rows.Split(',').Select(r => int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : throw new InvalidExportException("Not a row.")).Distinct()];
}
