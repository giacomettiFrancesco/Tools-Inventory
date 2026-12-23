using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ToolsInventory.Web.Security;

/// <summary>
/// What a form does is said only by its fields and by the path of the page. Otherwise a link to a page with some values in the
/// address would change what its buttons do: which row is saved, or whether a template is shared with everybody.
/// </summary>
public sealed class FormValuesOnlyFilter : IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!HttpMethods.IsGet(context.HttpContext.Request.Method) && !HttpMethods.IsHead(context.HttpContext.Request.Method))
        {
            context.ValueProviderFactories.RemoveType<QueryStringValueProviderFactory>();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
