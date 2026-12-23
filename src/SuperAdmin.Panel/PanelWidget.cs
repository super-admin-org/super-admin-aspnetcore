using System.Collections;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Html;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Panel.Widgets;

namespace SuperAdmin.Panel
{
    /// <summary>
    /// A part of a page: a box, a number, a table, tabs, an alert. The widgets are in <see cref="Widgets"/>; derive from this class
    /// for one of your own. A text converts to a <see cref="Text"/> widget, so <c>Content = "Hello"</c> works.
    /// </summary>
    public abstract class PanelWidget
    {
        /// <summary>The markup of the widget. Escape every text that you put in it.</summary>
        public abstract Task<IHtmlContent> RenderAsync(PanelContext context);

        public static implicit operator PanelWidget(string text) => new Text(text);

        internal static async Task<string> HtmlAsync(PanelWidget? widget, PanelContext context) =>
            widget is null ? "" : ValueText.Html(await widget.RenderAsync(context));

        /// <summary>A short id for the parts of a widget, unique on the page.</summary>
        internal static string NewId(string kind) => "sa-" + kind + "-" + Guid.NewGuid().ToString("N")[..10];

        internal static string E(string? text) => ValueText.Encode(text);

        internal static string Pick(string? style, string fallback, params string[] allowed) =>
            style is not null && allowed.Contains(style) ? style : fallback;
    }
}

namespace SuperAdmin.Panel.Widgets
{
    /// <summary>A text. It keeps its line breaks.</summary>
    public sealed class Text(string? text) : PanelWidget
    {
        public string? Value { get; } = text;

        public override Task<IHtmlContent> RenderAsync(PanelContext context) =>
            Task.FromResult<IHtmlContent>(new HtmlString("<div class=\"sa-text\">" + E(Value) + "</div>"));
    }

    /// <summary>Markup of your own. It is not escaped, so escape every value that you put in it.</summary>
    public sealed class Html(string? markup) : PanelWidget
    {
        public string? Markup { get; } = markup;

        public override Task<IHtmlContent> RenderAsync(PanelContext context) => Task.FromResult<IHtmlContent>(new HtmlString(Markup ?? ""));
    }

    /// <summary>A card with another widget inside, a title and a footer.</summary>
    public sealed class Box : PanelWidget
    {
        public string? Title { get; init; }

        public PanelWidget? Content { get; init; }

        public PanelWidget? Footer { get; init; }

        /// <summary>The admin can fold the box.</summary>
        public bool Collapsible { get; init; }

        /// <summary>The box starts folded. Needs <see cref="Collapsible"/>.</summary>
        public bool Collapsed { get; init; }

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var id = NewId("box");
            var html = new StringBuilder("<div class=\"card mb-3 sa-box\">");
            if (Title is not null || Collapsible)
            {
                html.Append("<div class=\"card-header d-flex align-items-center gap-2\"><span class=\"fw-semibold\">").Append(E(Title)).Append("</span>");
                if (Collapsible)
                {
                    html.Append("<button type=\"button\" class=\"btn btn-sm btn-link ms-auto p-0 sa-box-toggle\" data-bs-toggle=\"collapse\" data-bs-target=\"#").Append(id)
                        .Append("\" aria-expanded=\"").Append(Collapsed ? "false" : "true").Append("\" aria-controls=\"").Append(id)
                        .Append("\" aria-label=\"Open or close\"><i class=\"icon-angle-down\"></i></button>");
                }

                html.Append("</div>");
            }

            html.Append("<div id=\"").Append(id).Append("\" class=\"").Append(Collapsible ? Collapsed ? "collapse" : "collapse show" : "").Append("\">")
                .Append("<div class=\"card-body\">").Append(await HtmlAsync(Content, context)).Append("</div>");
            if (Footer is not null)
            {
                html.Append("<div class=\"card-footer\">").Append(await HtmlAsync(Footer, context)).Append("</div>");
            }

            return new HtmlString(html.Append("</div></div>").ToString());
        }
    }

    /// <summary>One number with a title, an icon and a link.</summary>
    public sealed class InfoBox : PanelWidget
    {
        public string? Title { get; init; }

        public object? Value { get; init; }

        /// <summary>An icon class, such as <c>icon-users</c>.</summary>
        public string? Icon { get; init; }

        /// <summary><c>primary</c>, <c>success</c>, <c>info</c>, <c>warning</c> or <c>danger</c>.</summary>
        public string Color { get; init; } = "primary";

        /// <summary>Where the link goes. A URL that starts with <c>/</c> is inside the application.</summary>
        public string? Url { get; init; }

        /// <summary>The text of the link.</summary>
        public string Link { get; init; } = "More";

        public override Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var color = Pick(Color, "primary", "primary", "success", "info", "warning", "danger", "secondary");
            var html = new StringBuilder("<div class=\"sa-card sa-stat sa-infobox mb-3\">");
            if (Icon is not null)
            {
                html.Append("<i class=\"").Append(E(Icon)).Append(" text-").Append(color).Append("\" aria-hidden=\"true\"></i>");
            }

            html.Append("<div class=\"flex-fill\"><div class=\"sa-stat-value\">").Append(E(Cell(Value))).Append("</div><small class=\"text-muted\">").Append(E(Title)).Append("</small></div>");
            if (Url is not null)
            {
                html.Append("<a class=\"small text-nowrap\" href=\"").Append(E(ValueText.AppUrl(Url, context.Http.Request.PathBase.Value ?? ""))).Append("\">")
                    .Append(E(Link)).Append(" <i class=\"icon-arrow-right\" aria-hidden=\"true\"></i></a>");
            }

            return Task.FromResult<IHtmlContent>(new HtmlString(html.Append("</div>").ToString()));
        }

        internal static string Cell(object? value) => value switch
        {
            null => "",
            DateTime or DateTimeOffset or DateOnly or TimeOnly or bool or Enum => ValueText.Show(value),
            IFormattable number when ValueText.IsNumber(value.GetType()) => number.ToString("#,0.##", CultureInfo.CurrentCulture),
            _ => ValueText.Show(value),
        };
    }

    /// <summary>Rows of values under headings. A value may be a widget or an <see cref="IHtmlContent"/> too.</summary>
    public sealed class Table : PanelWidget
    {
        public IEnumerable<string> Headers { get; init; } = Array.Empty<string>();

        public IEnumerable<IEnumerable<object?>> Rows { get; init; } = Array.Empty<IEnumerable<object?>>();

        /// <summary>The text of a table without rows.</summary>
        public string Empty { get; init; } = "Nothing to show.";

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var headers = Headers.ToList();
            var html = new StringBuilder();
            var any = false;
            foreach (var row in Rows)
            {
                if (!any)
                {
                    html.Append("<div class=\"table-responsive\"><table class=\"table table-sm align-middle mb-0 sa-table\">");
                    if (headers.Count > 0)
                    {
                        html.Append("<thead><tr>");
                        foreach (var header in headers)
                        {
                            html.Append("<th scope=\"col\">").Append(E(header)).Append("</th>");
                        }

                        html.Append("</tr></thead>");
                    }

                    html.Append("<tbody>");
                    any = true;
                }

                html.Append("<tr>");
                foreach (var value in row)
                {
                    html.Append("<td>").Append(value is PanelWidget widget ? await HtmlAsync(widget, context) : value is IHtmlContent ? ValueText.Html(value) : E(InfoBox.Cell(value))).Append("</td>");
                }

                html.Append("</tr>");
            }

            return new HtmlString(any ? html.Append("</tbody></table></div>").ToString() : "<p class=\"text-muted m-0\">" + E(Empty) + "</p>");
        }
    }

    /// <summary>One tab of <see cref="Tabs"/>.</summary>
    public sealed class Tab
    {
        public required string Title { get; init; }

        public PanelWidget? Content { get; init; }

        /// <summary>Makes the tab a link to another page.</summary>
        public string? Url { get; init; }

        /// <summary>The tab is open at first. Without it, the first tab is.</summary>
        public bool Active { get; init; }
    }

    /// <summary>The content of one tab at a time: <c>new Tabs { new Tab { Title = "A", Content = a }, ... }</c>.</summary>
    public sealed class Tabs : PanelWidget, IEnumerable<Tab>
    {
        private readonly List<Tab> _tabs = new();

        public void Add(Tab tab) => _tabs.Add(tab ?? throw new ArgumentNullException(nameof(tab)));

        public IEnumerator<Tab> GetEnumerator() => _tabs.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var id = NewId("tabs");
            var active = _tabs.FindIndex(t => t.Active && t.Url is null);
            active = active >= 0 ? active : _tabs.FindIndex(t => t.Url is null);
            var head = new StringBuilder("<ul class=\"nav nav-tabs mb-3\" role=\"tablist\">");
            var body = new StringBuilder("<div class=\"tab-content\">");
            var pathBase = context.Http.Request.PathBase.Value ?? "";
            for (var i = 0; i < _tabs.Count; i++)
            {
                var tab = _tabs[i];
                if (tab.Url is not null)
                {
                    head.Append("<li class=\"nav-item\"><a class=\"nav-link\" href=\"").Append(E(ValueText.AppUrl(tab.Url, pathBase))).Append("\">").Append(E(tab.Title)).Append("</a></li>");
                    continue;
                }

                var pane = id + "-" + i;
                var isActive = i == active;
                head.Append("<li class=\"nav-item\" role=\"presentation\"><button type=\"button\" class=\"nav-link").Append(isActive ? " active" : "")
                    .Append("\" data-bs-toggle=\"tab\" data-bs-target=\"#").Append(pane).Append("\" role=\"tab\" aria-controls=\"").Append(pane)
                    .Append("\" aria-selected=\"").Append(isActive ? "true" : "false").Append("\">").Append(E(tab.Title)).Append("</button></li>");
                body.Append("<div class=\"tab-pane").Append(isActive ? " active show" : "").Append("\" id=\"").Append(pane).Append("\" role=\"tabpanel\">")
                    .Append(await HtmlAsync(tab.Content, context)).Append("</div>");
            }

            return new HtmlString("<div class=\"sa-tabs mb-3\">" + head.Append("</ul>") + body.Append("</div>") + "</div>");
        }
    }

    /// <summary>A coloured message.</summary>
    public sealed class Alert : PanelWidget
    {
        /// <summary><c>success</c>, <c>info</c>, <c>warning</c> or <c>danger</c>.</summary>
        public string Style { get; init; } = "info";

        public string? Title { get; init; }

        public string? Text { get; init; }

        /// <summary>The admin can close it.</summary>
        public bool Dismissible { get; init; }

        public override Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var style = PanelWidget.Pick(Style, "info", "success", "info", "warning", "danger");
            var html = new StringBuilder("<div class=\"alert alert-").Append(style).Append(Dismissible ? " alert-dismissible fade show" : "").Append("\" role=\"alert\">");
            if (Title is not null)
            {
                html.Append("<div class=\"fw-semibold\">").Append(E(Title)).Append("</div>");
            }

            html.Append("<div class=\"sa-text\">").Append(E(Text)).Append("</div>");
            if (Dismissible)
            {
                html.Append("<button type=\"button\" class=\"btn-close\" data-bs-dismiss=\"alert\" aria-label=\"Close\"></button>");
            }

            return Task.FromResult<IHtmlContent>(new HtmlString(html.Append("</div>").ToString()));
        }
    }

    /// <summary>A note with a coloured edge.</summary>
    public sealed class Callout : PanelWidget
    {
        /// <summary><c>danger</c> (the default), <c>warning</c>, <c>info</c> or <c>success</c>.</summary>
        public string Style { get; init; } = "danger";

        public string? Title { get; init; }

        public string? Text { get; init; }

        public override Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var style = PanelWidget.Pick(Style, "danger", "success", "info", "warning", "danger");
            var html = new StringBuilder("<div class=\"sa-callout border-start border-4 border-").Append(style).Append(" bg-body-tertiary rounded-end p-3 mb-3\">");
            if (Title is not null)
            {
                html.Append("<div class=\"fw-semibold text-").Append(style).Append("-emphasis mb-1\">").Append(E(Title)).Append("</div>");
            }

            return Task.FromResult<IHtmlContent>(new HtmlString(html.Append("<div class=\"sa-text\">").Append(E(Text)).Append("</div></div>").ToString()));
        }
    }

    /// <summary>One picture of a <see cref="Carousel"/>.</summary>
    public sealed class Slide
    {
        /// <summary>The URL of the picture. A URL that starts with <c>/</c> is inside the application.</summary>
        public required string Image { get; init; }

        public string? Caption { get; init; }
    }

    /// <summary>Pictures one at a time, with buttons to the others.</summary>
    public sealed class Carousel : PanelWidget
    {
        public string? Title { get; init; }

        public IReadOnlyList<Slide> Slides { get; init; } = Array.Empty<Slide>();

        /// <summary>The height in pixels.</summary>
        public int Height { get; init; } = 300;

        public override Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var id = NewId("carousel");
            var pathBase = context.Http.Request.PathBase.Value ?? "";
            var height = Math.Clamp(Height, 50, 2000).ToString(CultureInfo.InvariantCulture);
            var html = new StringBuilder("<div class=\"sa-carousel mb-3\">");
            if (Title is not null)
            {
                html.Append("<div class=\"fw-semibold mb-2\">").Append(E(Title)).Append("</div>");
            }

            html.Append("<div id=\"").Append(id).Append("\" class=\"carousel slide\"><div class=\"carousel-inner rounded\">");
            for (var i = 0; i < Slides.Count; i++)
            {
                var slide = Slides[i];
                html.Append("<div class=\"carousel-item").Append(i == 0 ? " active" : "").Append("\"><img class=\"d-block w-100 object-fit-cover\" height=\"").Append(height)
                    .Append("\" style=\"height:").Append(height).Append("px\" src=\"").Append(E(ValueText.AppUrl(slide.Image, pathBase))).Append("\" alt=\"").Append(E(slide.Caption)).Append("\" />");
                if (slide.Caption is not null)
                {
                    html.Append("<div class=\"carousel-caption\"><p class=\"m-0 px-2 rounded bg-dark bg-opacity-50\">").Append(E(slide.Caption)).Append("</p></div>");
                }

                html.Append("</div>");
            }

            html.Append("</div>");
            if (Slides.Count > 1)
            {
                html.Append("<button class=\"carousel-control-prev\" type=\"button\" data-bs-target=\"#").Append(id).Append("\" data-bs-slide=\"prev\"><span class=\"carousel-control-prev-icon\" aria-hidden=\"true\"></span><span class=\"visually-hidden\">Previous</span></button>")
                    .Append("<button class=\"carousel-control-next\" type=\"button\" data-bs-target=\"#").Append(id).Append("\" data-bs-slide=\"next\"><span class=\"carousel-control-next-icon\" aria-hidden=\"true\"></span><span class=\"visually-hidden\">Next</span></button>");
            }

            return Task.FromResult<IHtmlContent>(new HtmlString(html.Append("</div></div>").ToString()));
        }
    }

    /// <summary>One title of <see cref="Collapse"/>.</summary>
    public sealed class CollapseItem
    {
        public required string Title { get; init; }

        public PanelWidget? Content { get; init; }

        /// <summary>Open at first.</summary>
        public bool Open { get; init; }
    }

    /// <summary>Titles that open their content. Opening one closes the others.</summary>
    public sealed class Collapse : PanelWidget, IEnumerable<CollapseItem>
    {
        private readonly List<CollapseItem> _items = new();

        public void Add(CollapseItem item) => _items.Add(item ?? throw new ArgumentNullException(nameof(item)));

        public IEnumerator<CollapseItem> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var id = NewId("collapse");
            var html = new StringBuilder("<div class=\"accordion mb-3\" id=\"").Append(id).Append("\">");
            for (var i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var part = id + "-" + i;
                html.Append("<div class=\"accordion-item\"><h2 class=\"accordion-header\"><button class=\"accordion-button").Append(item.Open ? "" : " collapsed")
                    .Append("\" type=\"button\" data-bs-toggle=\"collapse\" data-bs-target=\"#").Append(part).Append("\" aria-expanded=\"").Append(item.Open ? "true" : "false")
                    .Append("\" aria-controls=\"").Append(part).Append("\">").Append(E(item.Title)).Append("</button></h2>")
                    .Append("<div id=\"").Append(part).Append("\" class=\"accordion-collapse collapse").Append(item.Open ? " show" : "").Append("\" data-bs-parent=\"#").Append(id).Append("\">")
                    .Append("<div class=\"accordion-body\">").Append(await HtmlAsync(item.Content, context)).Append("</div></div></div>");
            }

            return new HtmlString(html.Append("</div>").ToString());
        }
    }

    /// <summary>
    /// Widgets side by side, or below each other on a phone. They share the width evenly; a <see cref="Span"/> takes 1 to 12 twelfths,
    /// and the others share the rest.
    /// </summary>
    public sealed class Row : PanelWidget, IEnumerable<PanelWidget>
    {
        private readonly List<PanelWidget> _items = new();

        public void Add(PanelWidget widget) => _items.Add(widget ?? throw new ArgumentNullException(nameof(widget)));

        public IEnumerator<PanelWidget> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var html = new StringBuilder("<div class=\"row g-3 sa-widget-row\">");
            foreach (var item in _items)
            {
                var width = item is Span span ? "col-lg-" + Math.Clamp(span.Width, 1, 12).ToString(CultureInfo.InvariantCulture) : "col-lg";
                html.Append("<div class=\"col-12 ").Append(width).Append("\">").Append(await HtmlAsync(item, context)).Append("</div>");
            }

            return new HtmlString(html.Append("</div>").ToString());
        }
    }

    /// <summary>A widget that takes 1 to 12 twelfths of a <see cref="Row"/>.</summary>
    public sealed class Span : PanelWidget
    {
        public int Width { get; init; } = 6;

        public PanelWidget? Content { get; init; }

        public override async Task<IHtmlContent> RenderAsync(PanelContext context) => new HtmlString(await HtmlAsync(Content, context));
    }

    /// <summary>Widgets below each other.</summary>
    public sealed class Stack : PanelWidget, IEnumerable<PanelWidget>
    {
        private readonly List<PanelWidget> _items = new();

        public void Add(PanelWidget widget) => _items.Add(widget ?? throw new ArgumentNullException(nameof(widget)));

        public IEnumerator<PanelWidget> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override async Task<IHtmlContent> RenderAsync(PanelContext context)
        {
            var html = new StringBuilder("<div class=\"sa-stack\">");
            foreach (var item in _items)
            {
                html.Append(await HtmlAsync(item, context));
            }

            return new HtmlString(html.Append("</div>").ToString());
        }
    }

    /// <summary>A Razor view of your application, such as <c>Name = "/Views/Admin/_Sales.cshtml"</c>, with a model.</summary>
    public sealed class Partial : PanelWidget
    {
        public required string Name { get; init; }

        public object? Model { get; init; }

        public override async Task<IHtmlContent> RenderAsync(PanelContext context) => new HtmlString(await ViewText.RenderAsync(context.Http, Name, Model));
    }
}
