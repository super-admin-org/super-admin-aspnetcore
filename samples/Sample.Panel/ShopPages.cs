using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SuperAdmin.Panel;
using SuperAdmin.Panel.Widgets;

namespace Sample.Panel;

/// <summary>The pages of the shop that are no list: the home page, a report, a form page, steps and the top bar.</summary>
public static class ShopPages
{
    /// <summary>The home page of the panel.</summary>
    public static async Task<PanelWidget?> DashboardAsync(PanelContext context)
    {
        var shop = context.Get<ShopDbContext>();
        var latest = await shop.Products.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(5)
            .Select(p => new { p.Name, p.Price, p.Stock }).ToListAsync(context.Cancelled);
        return new Stack
        {
            new Row
            {
                new InfoBox { Title = "Products", Value = await shop.Products.CountAsync(context.Cancelled), Icon = "icon-box", Url = "/admin/products" },
                new InfoBox { Title = "Published", Value = await shop.Products.CountAsync(p => p.Published, context.Cancelled), Icon = "icon-check", Color = "success" },
                new InfoBox { Title = "Out of stock", Value = await shop.Products.CountAsync(p => p.Stock == 0, context.Cancelled), Icon = "icon-exclamation-triangle", Color = "warning" },
                new InfoBox { Title = "Categories", Value = await shop.Categories.CountAsync(context.Cancelled), Icon = "icon-sitemap", Color = "info", Url = "/admin/categories" },
            },
            new Row
            {
                new Span
                {
                    Width = 8,
                    Content = new Box
                    {
                        Title = "Latest products",
                        Content = new Table { Headers = new[] { "Name", "Price", "Stock" }, Rows = latest.Select(p => new object?[] { p.Name, p.Price, p.Stock }) },
                    },
                },
                new Span
                {
                    Width = 4,
                    Content = new Box
                    {
                        Title = "Help",
                        Collapsible = true,
                        Content = new Collapse
                        {
                            new CollapseItem { Title = "Order the categories", Content = "Open Categories and drag a category by its handle.", Open = true },
                            new CollapseItem { Title = "Invite a customer", Content = "Open Invite and follow the steps." },
                        },
                    },
                },
            },
        };
    }

    /// <summary>A report: a page of widgets.</summary>
    public static async Task<PanelWidget?> ReportsAsync(PanelContext context)
    {
        var shop = context.Get<ShopDbContext>();
        var byStatus = await shop.Products.AsNoTracking().GroupBy(p => p.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), Stock = g.Sum(p => p.Stock) }).ToListAsync(context.Cancelled);
        return new Stack
        {
            new Callout { Style = "info", Title = "Stock by status", Text = "The numbers count every product, published or not." },
            new Tabs
            {
                new Tab
                {
                    Title = "Table",
                    Active = true,
                    Content = new Table
                    {
                        Headers = new[] { "Status", "Products", "Stock" },
                        Rows = byStatus.OrderBy(s => s.Status).Select(s => new object?[] { s.Status, s.Count, s.Stock }),
                    },
                },
                new Tab { Title = "Notes", Content = "Draft products are not on the website.\nProducts in review wait for an editor." },
            },
        };
    }

    /// <summary>A form that saves no row.</summary>
    public static FormPage<Announcement> Announcement { get; } = new()
    {
        Description = "Shows a message on the website.",
        Form = form =>
        {
            form.Text(a => a.Subject).Required();
            form.Textarea(a => a.Text).Required();
            form.Switch(a => a.Urgent);
        },
        Handle = (context, announcement) => Task.FromResult<string?>(announcement.Urgent
            ? $"\"{announcement.Subject}\" is on the website, at the top."
            : $"\"{announcement.Subject}\" is on the website."),
        Submit = "Publish",
        Confirm = "Publish this announcement on the website?",
    };

    /// <summary>A form in two steps.</summary>
    public static void Invite(PanelSteps steps)
    {
        steps.Description = "Invites a customer to the shop.";
        steps.Step<Invitee>("person", "Who", form =>
        {
            form.Text(p => p.Name).Required();
            form.Email(p => p.Email).Required();
        });
        steps.Step<Welcome>("welcome", "Welcome gift", form =>
        {
            form.Select(w => w.Gift).Options(new PanelOption("none", "No gift"), new PanelOption("mug", "A mug"), new PanelOption("bag", "A bag")).Required();
            form.Textarea(w => w.Note);
        });
        steps.FinishText = "Send the invitation";
        steps.Done((context, values) =>
        {
            var person = values.Get<Invitee>("person");
            var welcome = values.Get<Welcome>("welcome");
            return Task.FromResult<string?>($"{person.Name} is invited, with {(welcome.Gift == "none" ? "no gift" : "a " + welcome.Gift)}.");
        });
    }

    /// <summary>A badge in the top bar.</summary>
    public static Task<PanelNavbar> NavbarAsync(PanelContext context) =>
        Task.FromResult(new PanelNavbar { Right = { new Html("<span class=\"badge text-bg-warning\">Demo shop</span>") } });
}

public sealed class Announcement
{
    [StringLength(80)]
    public string Subject { get; set; } = "";

    public string Text { get; set; } = "";

    public bool Urgent { get; set; }
}

public sealed class Invitee
{
    public string Name { get; set; } = "";

    public string Email { get; set; } = "";
}

public sealed class Welcome
{
    public string Gift { get; set; } = "none";

    public string? Note { get; set; }
}
