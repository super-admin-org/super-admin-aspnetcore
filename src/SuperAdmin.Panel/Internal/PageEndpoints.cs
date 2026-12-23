using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel.Internal;

/// <summary>A page of the panel that is no resource: a page of widgets, a form page or steps.</summary>
internal sealed record PanelPageEntry(string Slug, string Title, PanelPageKind Kind, Func<ResourceInfo, IPanelPage> Make);

internal enum PanelPageKind
{
    Widgets,
    Form,
    Steps,
}

internal interface IPanelPage
{
    /// <summary>Checks the page and maps its endpoints.</summary>
    void Map(IEndpointRouteBuilder endpoints);
}

/// <summary>What the pages of the panel share.</summary>
internal static class PageForms
{
    /// <summary>The inputs that need a row or a DbContext, which a form page has neither of.</summary>
    private static readonly HashSet<FormInput> RowOnly = new()
    {
        FormInput.File, FormInput.Image, FormInput.MultipleFile, FormInput.MultipleImage, FormInput.BelongsTo, FormInput.BelongsToMany,
        FormInput.HasMany, FormInput.Rows, FormInput.Embeds,
    };

    public static FormEngine<T> Build<T>(Action<Form<T>> build, string where)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(build);
        var form = new Form<T>(null);
        build(form);
        if (form.Items.Count == 0)
        {
            throw new InvalidOperationException($"{where} has no inputs.");
        }

        form.Check();
        foreach (var item in form.All)
        {
            if (RowOnly.Contains(item.Input) || item.Related is not null || item.Nested is not null)
            {
                throw new InvalidOperationException($"{where} can't hold \"{item.Label}\", a {item.Input} input: it needs a row of the database.");
            }

            if (item.IsUnique)
            {
                throw new InvalidOperationException($"{where} can't check that \"{item.Label}\" is unique: it has no table.");
            }
        }

        return new FormEngine<T>(form);
    }

    /// <summary>The form of a page, as the create page draws its form.</summary>
    public static string Html(PanelContext context, string action, string fields, string buttons, string? message, string? confirm, string hidden = "")
    {
        var tokens = context.Get<IAntiforgery>().GetAndStoreTokens(context.Http);
        var html = new StringBuilder("<form method=\"post\" action=\"").Append(E(action)).Append("\" class=\"sa-form card\" data-sa-form novalidate");
        if (confirm is not null)
        {
            html.Append(" data-sa-confirm=\"").Append(E(confirm)).Append('"');
        }

        html.Append("><div class=\"card-body\">");
        if (message is not null)
        {
            html.Append("<div class=\"alert alert-danger\" role=\"alert\">").Append(E(message)).Append("</div>");
        }

        return html.Append("<input type=\"hidden\" name=\"").Append(E(tokens.FormFieldName)).Append("\" value=\"").Append(E(tokens.RequestToken)).Append("\" />")
            .Append(hidden).Append("<div data-manual=\"form-fields\">").Append(fields).Append("</div></div>")
            .Append("<div class=\"card-footer d-flex flex-wrap align-items-center gap-2\" data-manual=\"form-save\">").Append(buttons).Append("</div></form>")
            .ToString();
    }

    /// <summary>Why nothing was sent, when the problems are not all beside their inputs.</summary>
    public static string? Problems(FormRequest request, string? message) =>
        message ?? (request.Problems.Count > request.ProblemsShown ? string.Join(" ", request.Problems.Values.Distinct()) : null);

    public static Task ShowAsync(PanelContext context, string title, string? description, string html) =>
        ViewText.ShowAsync(context.Http, PageView.View, new PageView { Title = title, Description = description, Html = html });

    /// <summary>Shows the message on the page and loads it again, so a reload does not send the form twice.</summary>
    public static void Done(PanelContext context, string path, string? message)
    {
        var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(context.Http);
        flash[PanelGuard.FlashSuccess] = message ?? "Done.";
        flash.Save();
        context.Http.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.Http.Response.Headers.Location = (context.Http.Request.PathBase.Value ?? "") + path;
    }

    /// <summary>Makes a page for the Routes page and for "superadmin menu", like a list.</summary>
    public static IEndpointConventionBuilder Page(IEndpointConventionBuilder endpoint, string title) =>
        endpoint.WithDisplayName(title).WithMetadata(new ActionDescriptor { DisplayName = title });

    public static string E(string? text) => ValueText.Encode(text);
}

/// <summary>A page of widgets: <c>GET /admin/reports</c>.</summary>
internal sealed class WidgetPage(ResourceInfo info, Func<PanelContext, Task<PanelWidget?>> content) : IPanelPage
{
    public void Map(IEndpointRouteBuilder endpoints) =>
        PageForms.Page(endpoints.MapGet(info.Path, PanelGuard.Guarded(ShowAsync)), info.Title);

    private async Task ShowAsync(PanelContext context)
    {
        var widget = await content(context);
        var html = widget is null ? "" : await PanelWidget.HtmlAsync(widget, context);
        await PageForms.ShowAsync(context, info.Title, null, "<div data-manual=\"page\">" + html + "</div>");
    }
}

/// <summary>A form page: <c>GET</c> and <c>POST /admin/announce</c>.</summary>
internal sealed class FormPageEndpoints<T>(ResourceInfo info, FormPage<T> page) : IPanelPage
    where T : class, new()
{
    private FormEngine<T>? _engine;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        if (page.Handle is null)
        {
            throw new InvalidOperationException("The form page needs Handle.");
        }

        _engine = PageForms.Build(page.Form, "The form page");
        PageForms.Page(endpoints.MapGet(info.Path, PanelGuard.Guarded(ShowAsync)), info.Title);
        endpoints.MapPost(info.Path, PanelGuard.Guarded(SendAsync)).WithDisplayName("Send " + info.Title);
    }

    private async Task ShowAsync(PanelContext context)
    {
        var row = page.Fill is { } fill ? await fill(context) : New();
        await RenderAsync(context, row, new FormRequest(context, null, null, true, ""), null);
    }

    private async Task SendAsync(PanelContext context)
    {
        var request = new FormRequest(context, null, await context.Http.Request.ReadFormAsync(context.Cancelled), true, "");
        var row = New();
        await _engine!.ReadAsync(row, request, "");
        string? message = null;
        if (request.Problems.Count == 0)
        {
            try
            {
                PageForms.Done(context, info.Path, await page.Handle(context, row));
                return;
            }
            catch (PanelRefusedException refused)
            {
                message = refused.Message;
            }
        }

        context.Http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        await RenderAsync(context, row, request, message);
    }

    private async Task RenderAsync(PanelContext context, T row, FormRequest request, string? message)
    {
        var fields = await _engine!.HtmlAsync(row, request, "");
        var button = "<button type=\"submit\" class=\"btn btn-primary\"><i class=\"icon-paper-plane\"></i> " + PageForms.E(page.Submit) + "</button>";
        var path = (context.Http.Request.PathBase.Value ?? "") + info.Path;
        await PageForms.ShowAsync(context, info.Title, page.Description, PageForms.Html(context, path, fields, button, PageForms.Problems(request, message), page.Confirm));
    }

    private T New()
    {
        var row = new T();
        _engine!.ApplyDefaults(row);
        return row;
    }
}

/// <summary>A form in steps: <c>GET</c> and <c>POST /admin/invite</c>. The values so far travel in <c>_steps</c>, protected for the admin.</summary>
internal sealed class StepsEndpoints(ResourceInfo info, PanelSteps steps) : IPanelPage
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    public void Map(IEndpointRouteBuilder endpoints)
    {
        if (steps.Items.Count == 0)
        {
            throw new InvalidOperationException("The steps need a step: call steps.Step(...).");
        }

        if (steps.Finish is null)
        {
            throw new InvalidOperationException("The steps need steps.Done(...).");
        }

        foreach (var step in steps.Items)
        {
            step.Complete();
        }

        PageForms.Page(endpoints.MapGet(info.Path, PanelGuard.Guarded(context => RenderAsync(context, 0, new(), null, null))), info.Title);
        endpoints.MapPost(info.Path, PanelGuard.Guarded(SendAsync)).WithDisplayName("Send " + info.Title);
    }

    private async Task SendAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var (state, isLost) = Unprotect(context, form["_steps"].ToString());
        var index = int.TryParse(form["_step"], NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? Math.Clamp(at, 0, steps.Items.Count - 1) : 0;
        if (isLost && index > 0)
        {
            await RenderAsync(context, 0, new(), null, "These steps were open too long, or for another user, so they start again.");
            return;
        }

        var step = steps.Items[index];
        var request = new FormRequest(context, null, form, true, "");
        var values = await step.ReadAsync(state.TryGetValue(step.Key, out var json) ? step.Read(json) : null, request);
        var isFine = request.Problems.Count == 0;
        var go = form["_goto"].ToString();

        // Back, or a step that is done: no checks, but values without problems are kept.
        var to = go == "back" ? index - 1 : int.TryParse(go, NumberStyles.None, CultureInfo.InvariantCulture, out var picked) && picked < index ? picked : -1;
        if (to >= 0)
        {
            if (isFine)
            {
                state[step.Key] = step.Write(values);
            }

            await RenderAsync(context, to, state, null, null);
            return;
        }

        if (!isFine)
        {
            context.Http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await RenderAsync(context, index, state, (values, request), null);
            return;
        }

        state[step.Key] = step.Write(values);
        if (index < steps.Items.Count - 1)
        {
            await RenderAsync(context, index + 1, state, null, null);
            return;
        }

        if (steps.Items.FindIndex(s => !state.ContainsKey(s.Key)) is var missing and >= 0)
        {
            await RenderAsync(context, missing, state, null, null);
            return;
        }

        try
        {
            var all = steps.Items.ToDictionary(s => s.Key, s => s.Read(state[s.Key]) ?? throw new PanelRefusedException("The steps could not be read. Start again."));
            PageForms.Done(context, info.Path, await steps.Finish!(context, new StepValues(all)));
        }
        catch (PanelRefusedException refused)
        {
            context.Http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await RenderAsync(context, index, state, (values, request), refused.Message);
        }
    }

    /// <summary>Shows a step. <paramref name="sent"/> holds its values and request when they had problems, so the page shows them.</summary>
    private async Task RenderAsync(PanelContext context, int index, Dictionary<string, string> state, (object Values, FormRequest Request)? sent, string? message)
    {
        var step = steps.Items[index];
        var request = sent?.Request ?? new FormRequest(context, null, null, true, "");
        var values = sent?.Values ?? (state.TryGetValue(step.Key, out var json) ? step.Read(json) : null);
        var fields = await step.HtmlAsync(values, request);
        var isLast = index == steps.Items.Count - 1;

        // The first button of a form is the one that Enter presses, so it goes on.
        var buttons = new StringBuilder();
        if (index > 0)
        {
            buttons.Append("<button type=\"submit\" class=\"btn btn-outline-secondary\" name=\"_goto\" value=\"back\" data-sa-no-confirm><i class=\"icon-arrow-left\"></i> Back</button>");
        }

        buttons.Append(isLast
            ? "<button type=\"submit\" class=\"btn btn-primary\" name=\"_goto\" value=\"next\"><i class=\"icon-check\"></i> " + PageForms.E(steps.FinishText) + "</button>"
            : "<button type=\"submit\" class=\"btn btn-primary\" name=\"_goto\" value=\"next\">Next <i class=\"icon-arrow-right\"></i></button>");
        buttons.Append("<span class=\"ms-auto small text-muted\">Step ").Append(index + 1).Append(" of ").Append(steps.Items.Count).Append("</span>");

        var hidden = new StringBuilder("<button type=\"submit\" class=\"visually-hidden\" name=\"_goto\" value=\"next\" tabindex=\"-1\" aria-hidden=\"true\"></button>")
            .Append("<input type=\"hidden\" name=\"_steps\" value=\"").Append(PageForms.E(Protect(context, state))).Append("\" />")
            .Append("<input type=\"hidden\" name=\"_step\" value=\"").Append(index).Append("\" />")
            .Append("<ol class=\"sa-steps\" data-manual=\"steps\">");
        for (var i = 0; i < steps.Items.Count; i++)
        {
            var title = PageForms.E(steps.Items[i].Title);
            hidden.Append("<li class=\"").Append(i < index ? "sa-step-done" : i == index ? "sa-step-now" : "").Append('"').Append(i == index ? " aria-current=\"step\"" : "").Append('>')
                .Append(i < index ? $"<button type=\"submit\" name=\"_goto\" value=\"{i}\" data-sa-no-confirm>{title}</button>" : title).Append("</li>");
        }

        hidden.Append("</ol>");
        var path = (context.Http.Request.PathBase.Value ?? "") + info.Path;
        await PageForms.ShowAsync(context, info.Title, steps.Description,
            PageForms.Html(context, path, fields, buttons.ToString(), PageForms.Problems(request, message), isLast ? steps.Confirm : null, hidden.ToString()));
    }

    private ITimeLimitedDataProtector Protector(PanelContext context) =>
        context.Get<IDataProtectionProvider>().CreateProtector("SuperAdmin.Panel.Steps", info.Slug).ToTimeLimitedDataProtector();

    private string Protect(PanelContext context, Dictionary<string, string> state) =>
        Protector(context).Protect(JsonSerializer.Serialize(new StepState(context.User.UserId, state)), Lifetime);

    /// <summary>The values so far. Values of another user, or too old, are lost.</summary>
    private (Dictionary<string, string> State, bool IsLost) Unprotect(PanelContext context, string text)
    {
        if (text.Length == 0)
        {
            return (new(), true);
        }

        try
        {
            var state = JsonSerializer.Deserialize<StepState>(Protector(context).Unprotect(text));
            return state is not null && state.User == context.User.UserId ? (state.Values ?? new(), false) : (new(), true);
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            return (new(), true);
        }
    }

    private sealed record StepState(int User, Dictionary<string, string> Values);
}

/// <summary>The home page of the panel, when the application describes one with <c>panel.Dashboard(...)</c>.</summary>
internal sealed class PanelDashboard(IOptions<SuperAdminPanelOptions> options) : ISuperAdminDashboard
{
    public async Task<IHtmlContent?> RenderAsync(HttpContext http)
    {
        if (options.Value.DashboardContent is not { } content || await http.RequestServices.GetRequiredService<ICurrentAdmin>().GetAsync(http.RequestAborted) is not { } user)
        {
            return null;
        }

        var context = new PanelContext(http, user);
        return await content(context) is { } widget
            ? new HtmlString(PanelStyles.Link(http) + await PanelWidget.HtmlAsync(widget, context))
            : null;
    }
}

/// <summary>The content of the top bar, when the application describes it with <c>panel.Navbar(...)</c>.</summary>
internal sealed class PanelNavbarContent(IOptions<SuperAdminPanelOptions> options) : ISuperAdminNavbar
{
    public async Task<(IHtmlContent? Left, IHtmlContent? Right)> RenderAsync(HttpContext http)
    {
        if (options.Value.NavbarContent.Count == 0 || await http.RequestServices.GetRequiredService<ICurrentAdmin>().GetAsync(http.RequestAborted) is not { } user)
        {
            return (null, null);
        }

        var context = new PanelContext(http, user);
        var left = new StringBuilder();
        var right = new StringBuilder();
        foreach (var content in options.Value.NavbarContent)
        {
            var bar = await content(context);
            foreach (var widget in bar.Left)
            {
                left.Append(await PanelWidget.HtmlAsync(widget, context));
            }

            foreach (var widget in bar.Right)
            {
                right.Append(await PanelWidget.HtmlAsync(widget, context));
            }
        }

        // The stylesheet goes once, with the first content of the bar.
        var link = PanelStyles.Link(http);
        return (left.Length > 0 ? new HtmlString(link + left) : null, right.Length > 0 ? new HtmlString((left.Length > 0 ? "" : link) + right) : null);
    }
}

/// <summary>The stylesheet of the panel, for content in pages that SuperAdmin.Rbac draws. Once per request.</summary>
internal static class PanelStyles
{
    private static readonly object Key = new();

    public static string Link(HttpContext http)
    {
        if (!http.Items.TryAdd(Key, true))
        {
            return "";
        }

        return "<link rel=\"stylesheet\" href=\"" + ValueText.Encode((http.Request.PathBase.Value ?? "") + "/_content/SuperAdmin.Panel/panel.css") + "\" />";
    }
}
