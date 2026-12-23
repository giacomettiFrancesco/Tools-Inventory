using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;

namespace ToolsInventory.Web.Security;

/// <summary>
/// Receives the forms before the pages do (SEC-14): with a size limit that is small unless the page asks for more, and
/// within the time limit of the request. Left to the antiforgery filter, the reading would know neither, and whoever
/// sends one byte at a time would keep a request open for ever.
/// </summary>
public sealed class RequestBodyMiddleware(RequestDelegate next)
{
    private const long DefaultMaximum = 256 * 1024;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        // An error page is shown with the method and the headers of the request that has failed: there is nothing to read.
        var showingError = context.Features.Get<IStatusCodeReExecuteFeature>() is not null || context.Features.Get<IExceptionHandlerFeature>() is not null;
        var reading = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        if (reading && !showingError && (request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0 || request.HasFormContentType))
        {
            // No page sends one, and the fields inside it would be read as if they were in the address.
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (showingError || reading)
        {
            await next(context);
            return;
        }

        if (!HttpMethods.IsPost(request.Method))
        {
            // Pages answer any method, also without a handler for it.
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        var maximum = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize ?? DefaultMaximum;
        if (request.ContentLength > maximum)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = maximum;
        }

        if (request.HasFormContentType)
        {
            context.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = maximum }));
            try
            {
                await request.ReadFormAsync(context.RequestAborted);
            }
            catch (InvalidDataException)
            {
                // Without a declared length the limit is noticed only while reading.
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            catch (Exception error) when (error is (IOException and not BadHttpRequestException) or NotSupportedException or ArgumentException)
            {
                // Cut in the middle, or written in an alphabet that is not accepted.
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
        }

        await next(context);
    }
}
