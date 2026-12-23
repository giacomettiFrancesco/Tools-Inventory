using System.Net.Mime;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Web.Calibrations;

/// <summary>
/// The documents of a calibration (FR-021). A PDF opens in the browser; the other formats of the imported history are only
/// ever downloaded, with a type that no browser interprets (SEC-07).
/// </summary>
public static class DocumentEndpoint
{
    public static void MapCalibrationDocuments(this IEndpointRouteBuilder app) =>
        app.MapGet("/tarature/{id:int}/documenti/{number:int}", async (
            int id, int number, bool? scarica, HttpContext context, ReadCalibrations calibrations, IDocumentStore documents, CancellationToken token) =>
        {
            var document = (await calibrations.OneAsync(id, token))?.Documents.SingleOrDefault(d => d.Number == number);
            // First from the database to a temporary file, which goes away by itself, and only then to the browser. Streamed
            // directly, every slow download would keep a connection: a hundred of them would stop the site for everybody.
            await using var copy = new FileBufferingWriteStream();
            if (document is null || !await documents.CopyToAsync(id, number, copy, token))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var isPdf = document.ContentType == CalibrationDocument.Pdf;
            var disposition = new ContentDispositionHeaderValue(isPdf && scarica != true ? "inline" : "attachment");
            disposition.SetHttpFileName(document.FileName);
            context.Response.ContentType = isPdf ? CalibrationDocument.Pdf : MediaTypeNames.Application.Octet;
            context.Response.ContentLength = document.Size;
            context.Response.Headers.ContentDisposition = disposition.ToString();
            await copy.DrainBufferAsync(context.Response.Body, token);
        }).WithRequestTimeout(WebApp.LongRequestPolicy).RequireRateLimiting(WebApp.DownloadPolicy);
}
