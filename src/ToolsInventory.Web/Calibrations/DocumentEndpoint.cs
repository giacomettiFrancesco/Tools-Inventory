using System.Net.Mime;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Net.Http.Headers;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Web.Calibrations;

/// <summary>
/// The document of a calibration, streamed from the database (FR-021). A PDF opens in the browser; the other formats of
/// the imported history are only ever downloaded, with a type that no browser interprets (SEC-07).
/// </summary>
public static class DocumentEndpoint
{
    public static void MapCalibrationDocuments(this IEndpointRouteBuilder app) =>
        app.MapGet("/tarature/{id:int}/documento", async (
            int id, bool? scarica, HttpContext context, ReadCalibrations calibrations, IDocumentStore documents, CancellationToken token) =>
        {
            var document = (await calibrations.OneAsync(id, token))?.Document;
            if (document is null)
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
            await documents.CopyToAsync(id, context.Response.Body, token);
        }).WithRequestTimeout(WebApp.LongRequestPolicy);
}
