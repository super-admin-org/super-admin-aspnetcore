using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace SuperAdmin.Panel.Internal;

/// <summary>Renders Razor views: a view of the application into text, and a page of the panel as the response.</summary>
internal static class ViewText
{
    public static async Task<string> RenderAsync(HttpContext http, string name, object? model)
    {
        var engine = http.RequestServices.GetRequiredService<ICompositeViewEngine>();
        var action = new ActionContext(http, http.GetRouteData(), new ActionDescriptor());
        var found = engine.GetView(null, name, isMainPage: false);
        if (!found.Success)
        {
            found = engine.FindView(action, name, isMainPage: false);
        }

        if (!found.Success)
        {
            throw new InvalidOperationException($"The view \"{name}\" was not found. Looked in: {string.Join(", ", found.SearchedLocations)}.");
        }

        using var writer = new StringWriter();
        var data = new ViewDataDictionary(http.RequestServices.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model };
        var temp = new TempDataDictionary(http, http.RequestServices.GetRequiredService<ITempDataProvider>());
        await found.View.RenderAsync(new ViewContext(action, found.View, data, temp, writer, new HtmlHelperOptions()));
        return writer.ToString();
    }

    /// <summary>Shows a view of the panel, with the layout of SuperAdmin.Rbac, and the message of the last change once.</summary>
    public static async Task ShowAsync<TModel>(HttpContext http, string view, TModel model)
    {
        var flash = http.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(http);
        http.Response.OnStarting(() =>
        {
            flash.Save();
            return Task.CompletedTask;
        });
        var result = new ViewResult
        {
            ViewName = view,
            ViewData = new ViewDataDictionary<TModel>(http.RequestServices.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model },
            TempData = flash,
        };
        await result.ExecuteResultAsync(new ActionContext(http, http.GetRouteData(), new ActionDescriptor()));
    }
}
