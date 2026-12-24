using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>Shows the inputs of a form for a row, and reads a request into the row with the checks of each input.</summary>
internal sealed partial class FormEngine<T>
    where T : class
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly PasswordHasher<T> Passwords = new();

    private readonly IReadOnlyList<IProperty> _concurrency;
    private readonly RowKeys<T>? _keys;

    public FormEngine(Form<T> form)
    {
        Form = form;
        var entity = form.Entity is { } e && !e.IsOwned() && !form.IsNested ? e : null;
        _keys = entity is null ? null : new RowKeys<T>(entity);
        _concurrency = entity?.GetProperties().Where(p => p.IsConcurrencyToken && p.PropertyInfo is not null && !p.IsShadowProperty()).ToList()
                       ?? (IReadOnlyList<IProperty>)Array.Empty<IProperty>();
    }

    public Form<T> Form { get; }

    /// <summary>The values of <c>Default(...)</c>, for the create page.</summary>
    public void ApplyDefaults(T row)
    {
        foreach (var item in Form.All.Where(i => i.HasInitial && i.Write is not null))
        {
            item.Write!(row, Conditions.FitKind(item.Initial, item.Property));
        }
    }

    // Showing

    public async Task<string> HtmlAsync(T row, FormRequest request, string prefix)
    {
        if (prefix.Length == 0)
        {
            request.Row ??= row;
        }

        var html = new StringBuilder();
        if (prefix.Length == 0 && !request.IsNew)
        {
            foreach (var token in _concurrency)
            {
                html.Append(Hidden("_concurrency." + token.Name, request.Value("_concurrency." + token.Name) ?? TokenText(token.PropertyInfo!.GetValue(row))));
            }
        }

        await ItemsAsync(html, Form.Items, row, request, prefix);
        return html.ToString();
    }

    /// <summary>The headings of the table of a HasMany or Rows item.</summary>
    public IEnumerable<FormField<T>> Columns => Form.All.Where(i => i.Input != FormInput.Hidden);

    /// <summary>The cells of one row of a HasMany or Rows table. Returns the hidden inputs, for the last cell.</summary>
    public async Task<string> CellsAsync(StringBuilder html, T row, FormRequest request, string prefix)
    {
        var hidden = new StringBuilder();
        foreach (var item in Form.All)
        {
            var name = prefix + item.Name;
            if (item.Input == FormInput.Hidden)
            {
                hidden.Append(Hidden(name, Texts(item, row, request, name).FirstOrDefault()));
                continue;
            }

            var problem = Problem(request, name);
            html.Append("<td>");
            await ControlAsync(html, item, row, request, prefix, problem is not null, item.Label);
            Feedback(html, problem);
            html.Append("</td>");
        }

        return hidden.ToString();
    }

    private async Task ItemsAsync(StringBuilder html, IReadOnlyList<FormField<T>> items, T row, FormRequest request, string prefix)
    {
        if (items.Count > 0 && items[0].Input == FormInput.Tab)
        {
            await TabsAsync(html, items, row, request, prefix);
            return;
        }

        foreach (var item in items)
        {
            await ItemAsync(html, item, row, request, prefix);
        }
    }

    private async Task TabsAsync(StringBuilder html, IReadOnlyList<FormField<T>> tabs, T row, FormRequest request, string prefix)
    {
        var panes = new List<(string Id, string Title, string Html, bool HasProblem)>();
        foreach (var tab in tabs)
        {
            var before = request.ProblemsShown;
            var inner = new StringBuilder();
            await ItemsAsync(inner, tab.Members, row, request, prefix);
            panes.Add(("sa-tab-" + ++request.Counter, tab.Label, inner.ToString(), request.ProblemsShown > before));
        }

        var active = Math.Max(0, panes.FindIndex(p => p.HasProblem));
        html.Append("<ul class=\"nav nav-tabs mb-3\" role=\"tablist\" data-manual=\"form-tabs\">");
        for (var i = 0; i < panes.Count; i++)
        {
            var (id, title, _, hasProblem) = panes[i];
            html.Append("<li class=\"nav-item\" role=\"presentation\"><button type=\"button\" class=\"nav-link").Append(i == active ? " active" : "")
                .Append("\" data-bs-toggle=\"tab\" data-bs-target=\"#").Append(id).Append("\" role=\"tab\" aria-controls=\"").Append(id)
                .Append("\" aria-selected=\"").Append(i == active ? "true" : "false").Append("\">").Append(E(title))
                .Append(hasProblem ? " <span class=\"text-danger\" title=\"This tab has a problem\">●</span>" : "").Append("</button></li>");
        }

        html.Append("</ul><div class=\"tab-content\">");
        for (var i = 0; i < panes.Count; i++)
        {
            html.Append("<div class=\"tab-pane").Append(i == active ? " active" : "").Append("\" id=\"").Append(panes[i].Id)
                .Append("\" role=\"tabpanel\" tabindex=\"0\">").Append(panes[i].Html).Append("</div>");
        }

        html.Append("</div>");
    }

    private async Task ItemAsync(StringBuilder html, FormField<T> item, T row, FormRequest request, string prefix)
    {
        switch (item.Input)
        {
            case FormInput.Divider:
                html.Append(item.Label.Length == 0 ? "<hr class=\"my-4\" />" : "<h6 class=\"sa-divider\">" + E(item.Label) + "</h6>");
                return;
            case FormInput.Html:
                html.Append("<div class=\"mb-3\">");
                if (item.Label.Length > 0)
                {
                    html.Append("<div class=\"form-label\">").Append(E(item.Label)).Append("</div>");
                }

                html.Append(item.Content).Append("</div>");
                return;
            case FormInput.Fieldset:
                var id = "sa-set-" + ++request.Counter;
                var before = request.ProblemsShown;
                var inner = new StringBuilder();
                await ItemsAsync(inner, item.Members, row, request, prefix);
                var open = !item.IsCollapsed || request.ProblemsShown > before;
                html.Append("<fieldset class=\"sa-fieldset\"><legend><button type=\"button\" class=\"sa-fieldset-toggle").Append(open ? "" : " collapsed")
                    .Append("\" data-bs-toggle=\"collapse\" data-bs-target=\"#").Append(id).Append("\" aria-expanded=\"").Append(open ? "true" : "false")
                    .Append("\" aria-controls=\"").Append(id).Append("\">").Append(E(item.Label)).Append(" <i class=\"icon-angle-down\"></i></button></legend>")
                    .Append("<div class=\"collapse").Append(open ? " show" : "").Append("\" id=\"").Append(id).Append("\">").Append(inner).Append("</div></fieldset>");
                return;
            case FormInput.Row:
                html.Append("<div class=\"row gx-3\">");
                foreach (var member in item.Members)
                {
                    html.Append("<div class=\"").Append(member.Span > 0 ? "col-md-" + member.Span.ToString(Invariant) : "col-md").Append("\">");
                    await ItemAsync(html, member, row, request, prefix);
                    html.Append("</div>");
                }

                html.Append("</div>");
                return;
        }

        await FieldAsync(html, item, row, request, prefix);
        if (item.Conditions.Count == 0)
        {
            return;
        }

        var name = prefix + item.Name;
        var current = Texts(item, row, request, name).FirstOrDefault() ?? "";
        foreach (var (value, members) in item.Conditions)
        {
            var text = ValueText.Write(value);
            html.Append("<fieldset class=\"sa-when\" data-sa-when=\"").Append(E(name)).Append("\" data-sa-value=\"").Append(E(text)).Append('"')
                .Append(current == text ? "" : " hidden disabled").Append('>');
            await ItemsAsync(html, members, row, request, prefix);
            html.Append("</fieldset>");
        }
    }

    private async Task FieldAsync(StringBuilder html, FormField<T> item, T row, FormRequest request, string prefix)
    {
        var name = prefix + item.Name;
        if (item.Input == FormInput.Hidden)
        {
            html.Append(Hidden(name, Texts(item, row, request, name).FirstOrDefault()));
            return;
        }

        var id = Id(name);
        var problem = Problem(request, name);
        var endProblem = item.End is { } end ? Problem(request, prefix + end.Name) : null;
        html.Append("<div class=\"mb-3 sa-field\" data-sa-field=\"").Append(E(name)).Append("\">");
        if (item.Input != FormInput.Switch)
        {
            var isGroup = IsGroup(item);
            html.Append(isGroup ? "<div class=\"form-label\" id=\"" + id + "-label\">" : "<label class=\"form-label\" for=\"" + id + "\">")
                .Append(E(item.Label))
                .Append(item.IsRequired ? " <span class=\"text-danger\" aria-hidden=\"true\">*</span>" : "")
                .Append(isGroup ? "</div>" : "</label>");
        }

        await ControlAsync(html, item, row, request, prefix, problem is not null || endProblem is not null, null);
        Feedback(html, problem);
        Feedback(html, endProblem);
        if (item.HelpText is not null)
        {
            html.Append("<div class=\"form-text\">").Append(E(item.HelpText)).Append("</div>");
        }

        html.Append("</div>");
        if (item.IsConfirmed && !Locked(item, request))
        {
            var confirm = name + "_confirmation";
            var confirmProblem = Problem(request, confirm);
            html.Append("<div class=\"mb-3 sa-field\"><label class=\"form-label\" for=\"").Append(Id(confirm)).Append("\">Confirm ")
                .Append(E(item.Label.ToLowerInvariant())).Append("</label>")
                .Append(Input(item.Input == FormInput.Password ? "password" : item.Input == FormInput.Email ? "email" : "text", confirm, Id(confirm),
                    item.Input == FormInput.Password ? "" : request.Value(confirm) ?? "", confirmProblem is not null, null, item.Input == FormInput.Password ? " autocomplete=\"new-password\"" : ""));
            Feedback(html, confirmProblem);
            html.Append("</div>");
        }
    }

    /// <summary>
    /// Whether the item only shows its value. A part of the primary key is shown so on the edit page: EF Core can't change a key.
    /// </summary>
    private static bool Locked(FormField<T> item, FormRequest request) => item.IsLocked || (!request.IsNew && item.Property is { } property && property.IsKey());

    private static bool IsGroup(FormField<T> item) => item.Input is FormInput.Radio or FormInput.Checkbox or FormInput.Rate or FormInput.Tags or FormInput.List
        or FormInput.KeyValue or FormInput.MultipleFile or FormInput.MultipleImage or FormInput.HasMany or FormInput.Rows or FormInput.Embeds
        or FormInput.Listbox or FormInput.Display;

    private async Task ControlAsync(StringBuilder html, FormField<T> item, T row, FormRequest request, string prefix, bool invalid, string? aria)
    {
        var name = prefix + item.Name;
        var id = Id(name);
        var texts = Texts(item, row, request, name);
        var text = texts.FirstOrDefault() ?? "";
        var locked = item.IsDisabled ? " disabled" : Locked(item, request) ? " readonly" : "";
        var invalidClass = invalid ? " is-invalid" : "";
        var labelled = aria is null ? "" : " aria-label=\"" + E(aria) + "\"";
        switch (item.Input)
        {
            case FormInput.Display:
                html.Append("<div class=\"form-control-plaintext\"").Append(aria is null ? " aria-labelledby=\"" + id + "-label\"" : labelled).Append('>')
                    .Append(E(ValueText.Show((item.Shown ?? item.Read)(row)))).Append("</div>");
                return;
            case FormInput.Textarea:
                html.Append("<textarea class=\"form-control").Append(invalidClass).Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name))
                    .Append("\" rows=\"").Append(item.Lines.ToString(Invariant)).Append('"').Append(Placeholder(item)).Append(labelled).Append(locked).Append('>')
                    .Append(E(text)).Append("</textarea>");
                return;
            case FormInput.Switch:
                html.Append("<div class=\"form-check form-switch\"><input class=\"form-check-input").Append(invalidClass)
                    .Append("\" type=\"checkbox\" role=\"switch\" value=\"true\" id=\"").Append(id).Append("\" name=\"").Append(E(name)).Append('"')
                    .Append(text == "true" ? " checked" : "").Append(Locked(item, request) ? " disabled" : "").Append(labelled).Append(" />");
                if (aria is null)
                {
                    html.Append("<label class=\"form-check-label\" for=\"").Append(id).Append("\">").Append(E(item.Label)).Append("</label>");
                }

                html.Append("</div>");
                return;
            case FormInput.Select or FormInput.Timezone or FormInput.BelongsTo:
            {
                var choices = await ChoicesAsync(item, request);
                html.Append("<select class=\"form-select").Append(invalidClass).Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name)).Append('"')
                    .Append(Locked(item, request) ? " disabled" : "").Append(labelled).Append('>');
                if (!item.IsRequired || text.Length == 0 || choices.All(c => c.Value != text))
                {
                    html.Append("<option value=\"\">").Append(E(item.PlaceholderText ?? "—")).Append("</option>");
                }

                foreach (var (value, label) in choices)
                {
                    html.Append("<option value=\"").Append(E(value)).Append('"').Append(value == text ? " selected" : "").Append('>').Append(E(label)).Append("</option>");
                }

                html.Append("</select>");
                return;
            }

            case FormInput.MultipleSelect or FormInput.BelongsToMany:
            {
                var choices = await ChoicesAsync(item, request);
                html.Append("<select multiple class=\"form-select").Append(invalidClass).Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name))
                    .Append("\" size=\"").Append(Math.Clamp(choices.Count, 3, 8).ToString(Invariant)).Append('"').Append(Locked(item, request) ? " disabled" : "").Append(labelled).Append('>');
                foreach (var (value, label) in choices)
                {
                    html.Append("<option value=\"").Append(E(value)).Append('"').Append(texts.Contains(value) ? " selected" : "").Append('>').Append(E(label)).Append("</option>");
                }

                html.Append("</select>");
                return;
            }

            case FormInput.Listbox:
            {
                var choices = await ChoicesAsync(item, request);
                var disabled = Locked(item, request) ? " disabled" : "";
                html.Append("<div class=\"sa-listbox row g-2 align-items-center\" data-sa-listbox role=\"group\" aria-labelledby=\"").Append(id).Append("-label\">")
                    .Append("<div class=\"col\"><div class=\"small text-body-secondary mb-1\">Choices</div><select multiple size=\"8\" class=\"form-select\" data-sa-from aria-label=\"Choices\"").Append(disabled).Append('>');
                foreach (var (value, label) in choices.Where(c => !texts.Contains(c.Value)))
                {
                    html.Append("<option value=\"").Append(E(value)).Append("\">").Append(E(label)).Append("</option>");
                }

                html.Append("</select></div><div class=\"col-auto d-flex flex-column gap-2\">")
                    .Append("<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-move=\"to\" aria-label=\"Choose\"").Append(disabled).Append("><i class=\"icon-chevron-right\"></i></button>")
                    .Append("<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-move=\"from\" aria-label=\"Take back\"").Append(disabled).Append("><i class=\"icon-chevron-left\"></i></button>")
                    .Append("</div><div class=\"col\"><div class=\"small text-body-secondary mb-1\">Chosen</div><select multiple size=\"8\" class=\"form-select").Append(invalidClass)
                    .Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name)).Append("\" data-sa-to aria-label=\"Chosen\"").Append(disabled).Append('>');
                foreach (var (value, label) in choices.Where(c => texts.Contains(c.Value)))
                {
                    html.Append("<option value=\"").Append(E(value)).Append("\" selected>").Append(E(label)).Append("</option>");
                }

                html.Append("</select></div></div>");
                return;
            }

            case FormInput.Radio or FormInput.Checkbox:
            {
                var choices = await ChoicesAsync(item, request);
                var type = item.Input == FormInput.Radio ? "radio" : "checkbox";
                if (item.Input == FormInput.Radio && !item.IsRequired)
                {
                    choices = choices.Prepend(("", item.PlaceholderText ?? "None")).ToList();
                }

                html.Append("<div class=\"").Append(item.Style switch { "buttons" => "btn-group flex-wrap", "cards" => "sa-choices", _ => "sa-checks" })
                    .Append(invalid ? " is-invalid" : "").Append("\" role=\"").Append(type == "radio" ? "radiogroup" : "group").Append('"')
                    .Append(aria is null ? " aria-labelledby=\"" + id + "-label\"" : labelled).Append('>');
                for (var i = 0; i < choices.Count; i++)
                {
                    var (value, label) = choices[i];
                    var choiceId = id + "-" + i.ToString(Invariant);
                    var isChecked = type == "radio" ? value == text : texts.Contains(value);
                    var input = $"<input type=\"{type}\" id=\"{choiceId}\" name=\"{E(name)}\" value=\"{E(value)}\"{(isChecked ? " checked" : "")}{(Locked(item, request) ? " disabled" : "")}";
                    html.Append(item.Style switch
                    {
                        "buttons" => $"{input} class=\"btn-check\" autocomplete=\"off\" /><label class=\"btn btn-sm btn-outline-secondary\" for=\"{choiceId}\">{E(label)}</label>",
                        "cards" => $"<label class=\"sa-choice\" for=\"{choiceId}\">{input} class=\"form-check-input\" /> <span>{E(label)}</span></label>",
                        _ => $"<div class=\"form-check form-check-inline\">{input} class=\"form-check-input\" /><label class=\"form-check-label\" for=\"{choiceId}\">{E(label)}</label></div>",
                    });
                }

                html.Append("</div>");
                return;
            }

            case FormInput.Rate:
            {
                var high = (int)(item.High ?? 5);
                html.Append("<div class=\"sa-rate\" role=\"radiogroup\"").Append(aria is null ? " aria-labelledby=\"" + id + "-label\"" : labelled).Append('>');
                for (var star = high; star >= (int)(item.Low ?? 1); star--)
                {
                    var starId = id + "-" + star.ToString(Invariant);
                    var value = star.ToString(Invariant);
                    html.Append("<input type=\"radio\" class=\"btn-check\" id=\"").Append(starId).Append("\" name=\"").Append(E(name)).Append("\" value=\"").Append(value).Append('"')
                        .Append(value == text ? " checked" : "").Append(Locked(item, request) ? " disabled" : "").Append(" /><label for=\"").Append(starId).Append("\" title=\"")
                        .Append(value).Append("\" aria-label=\"").Append(value).Append("\"><i class=\"icon-star\"></i></label>");
                }

                html.Append("</div>");
                if (!item.IsRequired && !Locked(item, request))
                {
                    html.Append(" <button type=\"button\" class=\"btn btn-sm btn-link\" data-sa-rate-clear>Clear</button>");
                }

                return;
            }

            case FormInput.Slider:
                html.Append("<div class=\"d-flex align-items-center gap-3\"><input type=\"range\" class=\"form-range").Append(invalidClass).Append("\" id=\"").Append(id)
                    .Append("\" name=\"").Append(E(name)).Append("\" value=\"").Append(E(text)).Append('"').Append(NumberLimits(item)).Append(Locked(item, request) ? " disabled" : "")
                    .Append(labelled).Append(" data-sa-slider /><output class=\"sa-slider-value\" for=\"").Append(id).Append("\">").Append(E(text)).Append("</output></div>");
                return;
            case FormInput.Tags:
            {
                var choices = item.Choices is null ? new List<(string, string)>() : await ChoicesAsync(item, request);
                html.Append("<div class=\"sa-tags form-control").Append(invalidClass).Append("\" data-sa-tags=\"").Append(E(name)).Append("\">");
                foreach (var tag in texts.Where(t => t.Length > 0))
                {
                    html.Append("<span class=\"sa-tag badge text-bg-secondary\" data-sa-item>").Append(E(tag)).Append(Hidden(name, tag));
                    if (!Locked(item, request))
                    {
                        html.Append("<button type=\"button\" class=\"btn-close btn-close-white\" data-sa-item-remove aria-label=\"Remove ").Append(E(tag)).Append("\"></button>");
                    }

                    html.Append("</span>");
                }

                if (!Locked(item, request))
                {
                    html.Append("<input type=\"text\" class=\"sa-tag-input\" id=\"").Append(id).Append('"').Append(choices.Count > 0 ? " list=\"" + id + "-list\"" : "")
                        .Append(Placeholder(item)).Append(aria is null ? " aria-labelledby=\"" + id + "-label\"" : labelled).Append(" />");
                }

                html.Append("</div>");
                if (choices.Count > 0)
                {
                    html.Append("<datalist id=\"").Append(id).Append("-list\">");
                    foreach (var (value, _) in choices)
                    {
                        html.Append("<option value=\"").Append(E(value)).Append("\"></option>");
                    }

                    html.Append("</datalist>");
                }

                return;
            }

            case FormInput.List:
                html.Append("<div class=\"sa-list\" data-sa-list><div data-sa-items>");
                foreach (var one in texts)
                {
                    ListItem(html, item, name, one, aria ?? item.Label);
                }

                html.Append("</div>");
                if (!Locked(item, request))
                {
                    html.Append("<template>");
                    ListItem(html, item, name, "", aria ?? item.Label);
                    html.Append("</template>").Append(AddButton());
                }

                html.Append("</div>");
                return;
            case FormInput.KeyValue:
                html.Append("<div class=\"sa-list\" data-sa-list><div data-sa-items>");
                foreach (var (key, value) in Pairs(item, row, request, name))
                {
                    PairItem(html, item, name, key, value);
                }

                html.Append("</div>");
                if (!Locked(item, request))
                {
                    html.Append("<template>");
                    PairItem(html, item, name, "", "");
                    html.Append("</template>").Append(AddButton());
                }

                html.Append("</div>");
                return;
            case FormInput.File or FormInput.Image:
            {
                var current = item.Read(row) as string;
                if (!string.IsNullOrEmpty(current))
                {
                    html.Append("<div class=\"sa-file-current mb-2\">").Append(FileLink(item, current, request));
                    if (!Locked(item, request))
                    {
                        html.Append("<div class=\"form-check form-check-inline ms-3\"><input class=\"form-check-input\" type=\"checkbox\" name=\"").Append(E(name))
                            .Append(".remove\" value=\"1\" id=\"").Append(id).Append("-remove\"").Append(request.Value(name + ".remove") == "1" ? " checked" : "")
                            .Append(" /><label class=\"form-check-label\" for=\"").Append(id).Append("-remove\">Remove</label></div>");
                    }

                    html.Append("</div>");
                }

                if (!Locked(item, request))
                {
                    html.Append("<input type=\"file\" class=\"form-control").Append(invalidClass).Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name))
                        .Append("\" accept=\"").Append(E(string.Join(',', item.Extensions ?? FileRules.Files))).Append('"').Append(labelled)
                        .Append(" />");
                }

                return;
            }

            case FormInput.MultipleFile or FormInput.MultipleImage:
            {
                var current = FileList(item, row);
                var kept = request.Posted is null ? current : request.Values(name + ".keep").Where(current.Contains).ToList();
                html.Append("<div class=\"sa-files\" data-sa-files>");
                foreach (var path in kept)
                {
                    html.Append("<div class=\"sa-file\" data-sa-item>").Append(FileLink(item, path, request)).Append(Hidden(name + ".keep", path));
                    if (!Locked(item, request))
                    {
                        html.Append("<button type=\"button\" class=\"btn btn-sm btn-link text-danger\" data-sa-item-remove aria-label=\"Remove\"><i class=\"icon-times\"></i></button>");
                    }

                    html.Append("</div>");
                }

                html.Append("</div>");
                if (!Locked(item, request))
                {
                    html.Append("<input type=\"file\" multiple class=\"form-control").Append(invalidClass).Append("\" id=\"").Append(id).Append("\" name=\"").Append(E(name))
                        .Append("\" accept=\"").Append(E(string.Join(',', item.Extensions ?? FileRules.Files))).Append("\" aria-labelledby=\"").Append(id).Append("-label\" />");
                }

                return;
            }

            case FormInput.HasMany or FormInput.Rows or FormInput.Embeds:
                html.Append(await item.Nested!.HtmlAsync(row, request, name));
                return;
        }

        // One value in an input.
        var extra = item.Input switch
        {
            FormInput.Number or FormInput.Decimal or FormInput.Currency or FormInput.Year => NumberLimits(item),
            FormInput.Password => " autocomplete=\"new-password\"",
            FormInput.Icon => " data-sa-icon",
            FormInput.Datetime when item.ValueType != typeof(DateTimeOffset) && item.ValueType != typeof(DateTimeOffset?) => "",
            _ => "",
        } + Placeholder(item) + locked;
        var control = Input(InputType(item), name, id, text, invalid, aria, extra);
        if (item.End is { } end)
        {
            var endName = prefix + end.Name;
            control += "<span class=\"input-group-text\">to</span>"
                       + Input(InputType(end), endName, Id(endName), Texts(end, row, request, endName).FirstOrDefault() ?? "", invalid, end.Label, end.IsDisabled ? " disabled" : end.IsReadonly ? " readonly" : "");
        }

        var before = item.Input == FormInput.Icon ? "<i class=\"" + E(text) + "\" data-sa-icon-preview></i>" : item.PrependText;
        if (before is null && item.AppendText is null && item.End is null)
        {
            html.Append(control);
            return;
        }

        html.Append("<div class=\"input-group").Append(invalid ? " has-validation" : "").Append("\">");
        if (before is not null)
        {
            html.Append("<span class=\"input-group-text\">").Append(item.Input == FormInput.Icon ? before : Affix(before)).Append("</span>");
        }

        html.Append(control);
        if (item.AppendText is not null)
        {
            html.Append("<span class=\"input-group-text\">").Append(Affix(item.AppendText)).Append("</span>");
        }

        html.Append("</div>");
    }

    private static string InputType(FormField<T> item) => item.Input switch
    {
        FormInput.Email => "email",
        FormInput.Url => "url",
        FormInput.Phone => "tel",
        FormInput.Color => "color",
        FormInput.Password => "password",
        FormInput.Number or FormInput.Decimal or FormInput.Currency or FormInput.Year => "number",
        FormInput.Month => "month",
        FormInput.Date => "date",
        FormInput.Datetime => "datetime-local",
        FormInput.Time => "time",
        _ => "text",
    };

    private static string Input(string type, string name, string id, string value, bool invalid, string? aria, string extra) =>
        $"<input type=\"{type}\" class=\"{(type == "color" ? "form-control form-control-color" : "form-control")}{(invalid ? " is-invalid" : "")}\" id=\"{id}\" name=\"{E(name)}\" value=\"{E(value)}\"{(aria is null ? "" : " aria-label=\"" + E(aria) + "\"")}{extra} />";

    private static string NumberLimits(FormField<T> item)
    {
        var step = item.StepSize ?? (item.Input is FormInput.Year or FormInput.Rate || ValueText.IsWhole(item.ValueType) ? 1m : item.Input == FormInput.Slider ? 1m : (decimal?)null);
        return (item.Low is { } low ? " min=\"" + low.ToString(Invariant) + "\"" : "")
               + (item.High is { } high ? " max=\"" + high.ToString(Invariant) + "\"" : "")
               + " step=\"" + (step?.ToString(Invariant) ?? "any") + "\"";
    }

    private static string Placeholder(FormField<T> item) => item.PlaceholderText is null ? "" : " placeholder=\"" + E(item.PlaceholderText) + "\"";

    /// <summary>The text before or after an input: an icon class such as <c>icon-user</c> becomes the icon.</summary>
    private static string Affix(string text) => IconPattern().IsMatch(text) && text.StartsWith("icon-", StringComparison.Ordinal) ? "<i class=\"" + E(text) + "\"></i>" : E(text);

    private static string AddButton() => "<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-item-add><i class=\"icon-plus\"></i> Add</button>";

    private static void ListItem(StringBuilder html, FormField<T> item, string name, string value, string label)
    {
        html.Append("<div class=\"input-group mb-2\" data-sa-item><input type=\"text\" class=\"form-control\" name=\"").Append(E(name)).Append("\" value=\"").Append(E(value))
            .Append("\" aria-label=\"").Append(E(label)).Append('"').Append(item.IsLocked ? " readonly" : "").Append(" />");
        if (!item.IsLocked)
        {
            html.Append("<button type=\"button\" class=\"btn btn-outline-secondary\" data-sa-item-remove aria-label=\"Remove\"><i class=\"icon-times\"></i></button>");
        }

        html.Append("</div>");
    }

    private static void PairItem(StringBuilder html, FormField<T> item, string name, string key, string value)
    {
        var locked = item.IsLocked ? " readonly" : "";
        html.Append("<div class=\"input-group mb-2\" data-sa-item><input type=\"text\" class=\"form-control\" name=\"").Append(E(name)).Append(".key\" value=\"").Append(E(key))
            .Append("\" placeholder=\"Key\" aria-label=\"Key\"").Append(locked).Append(" /><input type=\"text\" class=\"form-control\" name=\"").Append(E(name))
            .Append(".value\" value=\"").Append(E(value)).Append("\" placeholder=\"Value\" aria-label=\"Value\"").Append(locked).Append(" />");
        if (!item.IsLocked)
        {
            html.Append("<button type=\"button\" class=\"btn btn-outline-secondary\" data-sa-item-remove aria-label=\"Remove\"><i class=\"icon-times\"></i></button>");
        }

        html.Append("</div>");
    }

    private static string FileLink(FormField<T> item, string path, FormRequest request)
    {
        var isWhole = path.StartsWith('/') || path.StartsWith("~/", StringComparison.Ordinal) || ValueText.SafeUrl(path) == "#" || path.Contains("://", StringComparison.Ordinal);
        var url = E(ValueText.AppUrl(isWhole ? path : request.FilesUrl.TrimEnd('/') + "/" + path, request.PathBase));
        var name = E(path.Split('?', '#')[0].TrimEnd('/').Split('/')[^1]);
        return item.Input is FormInput.Image or FormInput.MultipleImage
            ? $"<a href=\"{url}\" target=\"_blank\" rel=\"noopener\" title=\"{name}\"><img src=\"{url}\" class=\"sa-thumb\" alt=\"{name}\" loading=\"lazy\" /></a>"
            : $"<a href=\"{url}\" target=\"_blank\" rel=\"noopener\"><i class=\"icon-file\"></i> {name}</a>";
    }

    private static List<string> FileList(FormField<T> item, T row) =>
        (item.Read(row) as IEnumerable)?.Cast<object?>().Select(v => v?.ToString()).OfType<string>().Where(v => v.Length > 0).ToList() ?? new List<string>();

    private static string? Problem(FormRequest request, string name)
    {
        if (!request.Problems.TryGetValue(name, out var problem))
        {
            return null;
        }

        request.ProblemsShown++;
        return problem;
    }

    private static void Feedback(StringBuilder html, string? problem)
    {
        if (problem is not null)
        {
            html.Append("<div class=\"invalid-feedback d-block\">").Append(E(problem)).Append("</div>");
        }
    }

    private static async Task<List<(string Value, string Label)>> ChoicesAsync(FormField<T> item, FormRequest request)
    {
        var options = item.Related is { } related ? await related.OptionsAsync(request)
            : item.Choices is { } choices ? await choices.LoadAsync(request.Context)
            : Array.Empty<PanelOption>();
        return options.Select(o => (ValueText.Write(o.Value), o.Label)).ToList();
    }

    /// <summary>The texts that the inputs show: what the admin sent, or the value of the row.</summary>
    private static string[] Texts(FormField<T> item, T row, FormRequest request, string name)
    {
        if (request.Posted is not null && !item.IsFile && !Locked(item, request))
        {
            return item.Input switch
            {
                FormInput.Password => Array.Empty<string>(),
                FormInput.Switch => new[] { request.Values(name).Contains("true") ? "true" : "false" },
                _ => request.Values(name),
            };
        }

        if (item.Input == FormInput.Password)
        {
            return Array.Empty<string>();
        }

        if (request.IsNew && item.HasInitial && item.Write is null)
        {
            return TextsOf(item, item.Initial);
        }

        return item.Related is { } related ? related.Chosen(row).ToArray() : TextsOf(item, item.Read(row));
    }

    private static string[] TextsOf(FormField<T> item, object? value) => value switch
    {
        null => item.Input == FormInput.Switch ? new[] { "false" } : Array.Empty<string>(),
        string text => new[] { text },
        IDictionary => Array.Empty<string>(),
        IEnumerable list when item.IsList || item.Input == FormInput.List => list.Cast<object?>().Select(ValueText.Write).ToArray(),
        _ => new[] { One(item.Input, value) },
    };

    private static string One(FormInput input, object value) => (input, value) switch
    {
        (_, DateTime d) when d == default => "",
        (_, DateOnly d) when d == default => "",
        (_, DateTimeOffset d) when d == default => "",
        (FormInput.Month, DateOnly d) => d.ToString("yyyy-MM", Invariant),
        (FormInput.Month, DateTime d) => d.ToString("yyyy-MM", Invariant),
        (FormInput.Date, DateTime d) => d.ToString("yyyy-MM-dd", Invariant),
        (FormInput.Date, DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd", Invariant),
        (_, DateTimeOffset d) => ValueText.Write(d.UtcDateTime),
        (FormInput.Time, TimeSpan t) => t.ToString(t.Seconds == 0 ? @"hh\:mm" : @"hh\:mm\:ss", Invariant),
        _ => ValueText.Write(value),
    };

    private static IEnumerable<(string Key, string Value)> Pairs(FormField<T> item, T row, FormRequest request, string name)
    {
        if (request.Posted is not null && !Locked(item, request))
        {
            var keys = request.Values(name + ".key");
            var values = request.Values(name + ".value");
            return keys.Select((key, i) => (key, i < values.Length ? values[i] : ""));
        }

        var list = new List<(string, string)>();
        if (item.Read(row) is IDictionary pairs)
        {
            // A dictionary gives KeyValuePair items to foreach; its own enumerator gives the entries.
            var entry = pairs.GetEnumerator();
            while (entry.MoveNext())
            {
                list.Add((ValueText.Write(entry.Key), ValueText.Write(entry.Value)));
            }
        }

        return list;
    }

    private static string TokenText(object? value) => value is byte[] bytes ? Convert.ToBase64String(bytes) : ValueText.Write(value);

    private static string Hidden(string name, string? value) => $"<input type=\"hidden\" name=\"{E(name)}\" value=\"{E(value)}\" />";

    /// <summary>An id for the input: <c>Variants[r1].Sku</c> becomes <c>f-Variants-r1--Sku</c>.</summary>
    private static string Id(string name)
    {
        var id = new StringBuilder("f-", name.Length + 2);
        foreach (var c in name)
        {
            id.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-');
        }

        return id.ToString();
    }

    private static string E(string? text) => ValueText.Encode(text);

    // Reading

    /// <summary>
    /// Reads the request into the row, then runs the checks of the application and, for the entity itself, the checks of unique values.
    /// The problems go to <see cref="FormRequest.Problems"/>. Files are only checked: <see cref="FormRequest.StoreAsync"/> saves them.
    /// </summary>
    public async Task ReadAsync(T row, FormRequest request, string prefix)
    {
        if (prefix.Length == 0)
        {
            request.Row ??= row;
        }

        if (prefix.Length == 0 && !request.IsNew)
        {
            foreach (var token in _concurrency)
            {
                if (request.Value("_concurrency." + token.Name) is not { } text)
                {
                    continue;
                }

                object? original;
                if (token.ClrType == typeof(byte[]))
                {
                    try
                    {
                        original = Convert.FromBase64String(text);
                    }
                    catch (FormatException)
                    {
                        throw new PanelRefusedException("This page is out of date. Load it again.");
                    }
                }
                else if (!ValueText.TryParse(token.ClrType, text, out original, out _))
                {
                    throw new PanelRefusedException("This page is out of date. Load it again.");
                }

                request.Database.Entry(row).Property(token.Name).OriginalValue = Conditions.FitKind(original, token);
            }
        }

        var bound = new List<(FormField<T> Item, string Name, object? Value)>();
        await BindItemsAsync(Form.Items, row, request, prefix, bound);
        foreach (var (item, name, value) in bound)
        {
            if (request.Problems.ContainsKey(name))
            {
                continue;
            }

            foreach (var check in item.Checks)
            {
                if (check(row, value) is { Length: > 0 } problem)
                {
                    request.Problem(name, problem);
                    break;
                }
            }
        }

        if (_keys is not null)
        {
            foreach (var (item, name, _) in bound.Where(b => b.Item.IsUnique))
            {
                if (!request.Problems.ContainsKey(name) && await IsTakenAsync(item, row, request))
                {
                    request.Problem(name, "This value is taken already.");
                }
            }
        }
    }

    private async Task BindItemsAsync(IEnumerable<FormField<T>> items, T row, FormRequest request, string prefix, List<(FormField<T>, string, object?)> bound)
    {
        foreach (var item in items)
        {
            if (item.IsLayout)
            {
                await BindItemsAsync(item.Members, row, request, prefix, bound);
                continue;
            }

            if (!Locked(item, request))
            {
                await BindOneAsync(item, row, request, prefix, bound);
                if (item.End is { } end && !Locked(end, request))
                {
                    await BindOneAsync(end, row, request, prefix, bound);
                    if (item.Read(row) is IComparable start && end.Read(row) is { } finish && !request.Problems.ContainsKey(prefix + item.Name)
                        && !request.Problems.ContainsKey(prefix + end.Name) && start.CompareTo(finish) > 0)
                    {
                        request.Problem(prefix + end.Name, "The end can't be before the start.");
                    }
                }
            }

            if (item.Conditions.Count > 0)
            {
                var current = item.Related is { } related ? related.Chosen(row).FirstOrDefault() ?? "" : ValueText.Write(item.Read(row));
                foreach (var (value, members) in item.Conditions)
                {
                    if (current == ValueText.Write(value))
                    {
                        await BindItemsAsync(members, row, request, prefix, bound);
                    }
                }
            }
        }
    }

    private async Task BindOneAsync(FormField<T> item, T row, FormRequest request, string prefix, List<(FormField<T>, string, object?)> bound)
    {
        var name = prefix + item.Name;
        if (item.Nested is { } nested)
        {
            await nested.BindAsync(row, request, name);
            return;
        }

        if (item.Related is { } related)
        {
            var keys = request.Values(name).Select(ValueText.Clean).Where(k => k.Length > 0).Distinct().ToList();
            if (keys.Count == 0 && item.IsRequired)
            {
                request.Problem(name, item.IsList ? "Choose at least one." : "Choose one of the options.");
                return;
            }

            if (keys.Count > RowKeys<T>.Most || (!item.IsList && keys.Count > 1) || !await related.SetAsync(row, keys, request))
            {
                request.Problem(name, "Choose one of the options.");
                return;
            }

            bound.Add((item, name, item.IsList ? keys : item.Read(row)));
            return;
        }

        if (item.IsFile)
        {
            Files(item, row, request, name);
            return;
        }

        var texts = request.Values(name);
        object? value;
        switch (item.Input)
        {
            case FormInput.Switch:
                value = texts.Contains("true");
                break;
            case FormInput.Password:
                var secret = (texts.FirstOrDefault() ?? "").Replace("\0", "", StringComparison.Ordinal);
                if (secret.Length == 0)
                {
                    if (request.IsNew && item.IsRequired)
                    {
                        request.Problem(name, "Enter a password.");
                    }

                    return;
                }

                if (item.IsConfirmed && request.Value(name + "_confirmation") != secret)
                {
                    request.Problem(name + "_confirmation", "The two passwords are not the same.");
                    return;
                }

                var hash = item.Hasher is { } hasher ? hasher(row, secret) : Passwords.HashPassword(row, secret);
                if (item.Property?.GetMaxLength() is { } room && hash.Length > room)
                {
                    throw new InvalidOperationException($"The hash of \"{item.Label}\" has {hash.Length} characters, more than its column takes.");
                }

                item.Write!(row, hash);
                bound.Add((item, name, secret));
                return;
            case FormInput.Tags or FormInput.List:
                var words = texts.Select(ValueText.Clean).Where(t => t.Length > 0);
                var list = (item.Input == FormInput.Tags ? words.Distinct(StringComparer.Ordinal) : words).Take(RowKeys<T>.Most).Cast<object?>().ToList();
                if (list.Count == 0 && item.IsRequired)
                {
                    request.Problem(name, "Enter at least one.");
                    return;
                }

                value = ListEditor.Make(item.ValueType, list);
                break;
            case FormInput.MultipleSelect or FormInput.Checkbox or FormInput.Listbox:
                var type = ListEditor.ItemOf(item.ValueType)!;
                var allowed = (await ChoicesAsync(item, request)).Select(c => c.Value).ToHashSet();
                var chosen = new List<object?>();
                foreach (var text in texts.Select(ValueText.Clean).Where(t => t.Length > 0).Distinct())
                {
                    if (!allowed.Contains(text) || !ValueText.TryParse(type, text, out var one, out _))
                    {
                        request.Problem(name, "Choose one of the options.");
                        return;
                    }

                    chosen.Add(one);
                }

                if (chosen.Count == 0 && item.IsRequired)
                {
                    request.Problem(name, "Choose at least one.");
                    return;
                }

                value = ListEditor.Make(item.ValueType, chosen);
                break;
            case FormInput.KeyValue:
                var keys = request.Values(name + ".key");
                var values = request.Values(name + ".value");
                var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var i = 0; i < keys.Length && i < RowKeys<T>.Most; i++)
                {
                    var key = ValueText.Clean(keys[i]);
                    if (key.Length == 0)
                    {
                        continue;
                    }

                    if (!pairs.TryAdd(key, i < values.Length ? ValueText.Clean(values[i]) : ""))
                    {
                        request.Problem(name, $"The key \"{key}\" is there twice.");
                        return;
                    }
                }

                if (pairs.Count == 0 && item.IsRequired)
                {
                    request.Problem(name, "Enter at least one.");
                    return;
                }

                value = pairs;
                break;
            default:
                var (problem, read) = await OneAsync(item, ValueText.Clean(texts.FirstOrDefault()), request);
                if (problem is not null)
                {
                    request.Problem(name, problem);
                    return;
                }

                value = Conditions.FitKind(read, item.Property);
                break;
        }

        if (Annotate(item, row, value, request) is { } trouble)
        {
            request.Problem(name, trouble);
            return;
        }

        if (item.IsConfirmed && ValueText.Clean(request.Value(name + "_confirmation")) != ValueText.Clean(texts.FirstOrDefault()))
        {
            request.Problem(name + "_confirmation", "The two values are not the same.");
            return;
        }

        item.Write!(row, value);
        bound.Add((item, name, value));
    }

    /// <summary>Reads the text of an input of one value, and checks it. Returns the problem, or the value.</summary>
    private static async Task<(string? Problem, object? Value)> OneAsync(FormField<T> item, string text, FormRequest request)
    {
        var type = item.ValueType;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (text.Length == 0)
        {
            if (item.IsRequired)
            {
                return (item.HasChoices || item.Input is FormInput.Radio or FormInput.Rate ? "Choose one of the options." : "Enter a value.", null);
            }

            return (null, target == typeof(string) ? (TakesNull(item) ? null : "")
                : type.IsValueType && Nullable.GetUnderlyingType(type) is null ? Activator.CreateInstance(type)
                : null);
        }

        object? value;
        if (item.Input == FormInput.Month)
        {
            if (!MonthPattern().IsMatch(text))
            {
                return ("Enter a month, such as 2026-05.", null);
            }

            var first = DateOnly.ParseExact(text + "-01", "yyyy-MM-dd", Invariant);
            value = target == typeof(string) ? text : target == typeof(DateOnly) ? first : first.ToDateTime(TimeOnly.MinValue);
        }
        else if (!ValueText.TryParse(type, text, out value, out var problem))
        {
            return (problem, null);
        }

        var kind = item.Input switch
        {
            FormInput.Email => EmailPattern().IsMatch(text) ? null : "Enter an email address, such as name@example.com.",
            FormInput.Url => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? null : "Enter a web address that starts with http:// or https://.",
            FormInput.Ip => IPAddress.TryParse(text, out var address) && (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 || text.Count(c => c == '.') == 3)
                ? null : "Enter an IP address, such as 192.168.0.1.",
            FormInput.Color => ColorPattern().IsMatch(text) ? null : "Enter a colour, such as #1e90ff.",
            FormInput.Phone => PhonePattern().IsMatch(text) ? null : "Enter a phone number, such as +880 1712 345678.",
            FormInput.Icon => IconPattern().IsMatch(text) ? null : "Enter icon classes, such as icon-user.",
            _ => null,
        };
        if (kind is not null)
        {
            return (kind, null);
        }

        if ((item.Low is not null || item.High is not null) && ValueText.IsNumber(type))
        {
            decimal number;
            try
            {
                number = Convert.ToDecimal(value, Invariant);
            }
            catch (OverflowException)
            {
                return ("This number is too large or too small.", null);
            }

            if (number < item.Low)
            {
                return ("Enter at least " + item.Low.Value.ToString(Invariant) + ".", null);
            }

            if (number > item.High)
            {
                return ("Enter at most " + item.High.Value.ToString(Invariant) + ".", null);
            }
        }

        if (item.Choices is not null && item.Input != FormInput.Tags && (await ChoicesAsync(item, request)).All(c => c.Value != ValueText.Write(value)))
        {
            return ("Choose one of the options.", null);
        }

        return (null, value);
    }

    private static bool TakesNull(FormField<T> item) =>
        item.ValueType.IsValueType ? Nullable.GetUnderlyingType(item.ValueType) is not null
        : item.Property is { } property ? property.IsNullable
        : item.Member is null || new NullabilityInfoContext().Create(item.Member).WriteState != NullabilityState.NotNull;

    /// <summary>The length of the column, and the data annotations of the property, such as <c>[Range]</c>.</summary>
    private static string? Annotate(FormField<T> item, T row, object? value, FormRequest request)
    {
        if (value is string words && item.Property?.GetMaxLength() is { } most && words.Length > most)
        {
            return $"Enter at most {most.ToString(Invariant)} characters.";
        }

        if (item.Member is null || !item.Member.IsDefined(typeof(ValidationAttribute), true))
        {
            return null;
        }

        var results = new List<ValidationResult>();
        var validation = new ValidationContext(row, request.Context.Services, null) { MemberName = item.Member.Name, DisplayName = item.Label };
        return Validator.TryValidateValue(value!, validation, results, item.Member.GetCustomAttributes<ValidationAttribute>(true))
            ? null
            : results[0].ErrorMessage ?? "This value can't be used.";
    }

    /// <summary>Checks the files of an input. They are saved once all values are fine.</summary>
    private static void Files(FormField<T> item, T row, FormRequest request, string name)
    {
        var uploads = request.Files(name);
        if (!item.IsList && uploads.Count > 1)
        {
            uploads = uploads.Take(1).ToList();
        }

        var extensions = item.Extensions ?? FileRules.Files;
        if (uploads.Count > RowKeys<T>.Most)
        {
            request.Problem(name, "Choose fewer files.");
            return;
        }

        foreach (var file in uploads)
        {
            var extension = FileRules.Allowed(file.FileName, extensions);
            if (extension is null)
            {
                request.Problem(name, "Choose a file of the type " + string.Join(", ", extensions) + ".");
                return;
            }

            if (file.Length > item.MostBytes)
            {
                request.Problem(name, "Choose a file of at most " + ValueText.FileSize(item.MostBytes) + ".");
                return;
            }

            if (FileRules.Images.Contains(extension))
            {
                using var content = file.OpenReadStream();
                var head = new byte[16];
                var length = content.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                if (!FileRules.LooksLike(extension, head.AsSpan(0, length)))
                {
                    request.Problem(name, $"\"{file.FileName}\" is not a picture of the type {extension}.");
                    return;
                }
            }
        }

        var folder = item.Folder ?? (item.Input is FormInput.Image or FormInput.MultipleImage ? "images" : "files");
        if (!item.IsList)
        {
            var old = item.Read(row) as string;
            var remove = request.Value(name + ".remove") == "1";
            if (uploads.Count == 0 && (remove || string.IsNullOrEmpty(old)))
            {
                if (item.IsRequired)
                {
                    request.Problem(name, "Choose a file.");
                    return;
                }

                if (!remove)
                {
                    return;
                }
            }
            else if (uploads.Count == 0)
            {
                return;
            }

            request.Upload(uploads, folder, paths =>
            {
                item.Write!(row, paths.Count > 0 ? paths[0] : TakesNull(item) ? null : "");
                if (!string.IsNullOrEmpty(old))
                {
                    request.Replaced.Add((row, item.Member?.Name ?? item.Name, old));
                }
            });
            return;
        }

        var current = FileList(item, row);
        var keep = request.Values(name + ".keep").Where(current.Contains).Distinct().ToList();
        if (keep.Count + uploads.Count == 0 && item.IsRequired)
        {
            request.Problem(name, "Choose at least one file.");
            return;
        }

        if (uploads.Count == 0 && keep.Count == current.Count)
        {
            return;
        }

        request.Upload(uploads, folder, paths =>
        {
            item.Write!(row, ListEditor.Make(item.ValueType, keep.Concat(paths).Cast<object?>().ToList()));
            request.Replaced.AddRange(current.Except(keep).Select(path => ((object)row, item.Member?.Name ?? item.Name, path)));
        });
    }

    private async Task<bool> IsTakenAsync(FormField<T> item, T row, FormRequest request)
    {
        var value = item.Read(row);
        if (value is null)
        {
            return false;
        }

        var parameter = Expression.Parameter(typeof(T), "row");
        Expression match = Expression.Equal(Expression.Property(parameter, item.Member!), Conditions.Value(value, item.Member!.PropertyType));
        if (!request.IsNew && _keys!.Match(new[] { _keys.Of(row) }) is { } self)
        {
            match = Expression.AndAlso(match, Expression.Not(Rebind.Body(self, parameter)));
        }

        return await request.Database.Set<T>().AnyAsync(Expression.Lambda<Func<T, bool>>(match, parameter), request.Context.Cancelled);
    }

    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex MonthPattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorPattern();

    [GeneratedRegex(@"^\+?[0-9 ()./-]{3,30}$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex("^[a-z0-9 _-]{1,100}$")]
    private static partial Regex IconPattern();
}
