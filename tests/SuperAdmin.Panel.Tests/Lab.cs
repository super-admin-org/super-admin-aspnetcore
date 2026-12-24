using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Html;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SuperAdmin.Panel.Tests;

public enum Level
{
    Low = 1,

    [Display(Name = "Very high")]
    High = 5,
}

/// <summary>A row for the options that the sample shop does not use.</summary>
public sealed class Item
{
    public int Id { get; set; }

    [StringLength(20)]
    public string Code { get; set; } = "";

    public string? Note { get; set; }

    public string? Markup { get; set; }

    public string? Url { get; set; }

    public string ApiKey { get; set; } = "k-1";

    public string? ChangedBy { get; set; }

    public Level Level { get; set; } = Level.Low;

    public bool? Approved { get; set; }

    public short Rank { get; set; }

    public double Weight { get; set; }

    public DateTime Due { get; set; } = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    public DateTime? DoneAt { get; set; }

    public TimeOnly Opens { get; set; } = new(9, 0);

    public bool IsRemoved { get; set; }

    public int? ParentId { get; set; }

    public Item? Parent { get; set; }

    public List<Item> Children { get; set; } = new();

    public List<int> Scores { get; set; } = new();
}

/// <summary>A row without a key, such as one of a view.</summary>
public sealed class Total
{
    public string Name { get; set; } = "";

    public int Count { get; set; }
}

public enum CardKind
{
    Text,
    Video,
}

/// <summary>A row with an input of each kind, for the forms.</summary>
public sealed class Card
{
    public int Id { get; set; }

    [StringLength(40)]
    public string Title { get; set; } = "";

    public string? Email { get; set; }

    public string? Website { get; set; }

    public string? Color { get; set; }

    public string? Secret { get; set; }

    public CardKind Kind { get; set; }

    public string? VideoUrl { get; set; }

    public decimal Amount { get; set; }

    public int? Stars { get; set; }

    public int Year { get; set; }

    public string? Month { get; set; }

    public DateOnly? StartsOn { get; set; }

    public DateOnly? EndsOn { get; set; }

    public DateTime? MeetsAt { get; set; }

    public TimeOnly? Opens { get; set; }

    public bool Active { get; set; }

    public List<string> Labels { get; set; } = new();

    public List<string> Links { get; set; } = new();

    public List<int> Days { get; set; } = new();

    public Dictionary<string, string> Extras { get; set; } = new();

    public string? Picture { get; set; }

    public List<string> Files { get; set; } = new();

    public int? ItemId { get; set; }

    public Item? Item { get; set; }

    public List<Item> Related { get; set; } = new();

    public List<CardLine> Lines { get; set; } = new();

    public Address? Address { get; set; }

    public List<Step> Steps { get; set; } = new();

    public string Origin { get; set; } = "lab";

    public int Version { get; set; }
}

public sealed class CardLine
{
    public int Id { get; set; }

    public int CardId { get; set; }

    [StringLength(30)]
    public string Text { get; set; } = "";

    public int Quantity { get; set; }
}

/// <summary>Kept as JSON in a column of the card.</summary>
public sealed class Address
{
    public string? City { get; set; }

    public string? Zip { get; set; }
}

/// <summary>Kept as JSON in a column of the card.</summary>
public sealed class Step
{
    public string Name { get; set; } = "";

    public int Minutes { get; set; }
}

/// <summary>A row that belongs to an admin user.</summary>
public sealed class Ticket
{
    public int Id { get; set; }

    [StringLength(40)]
    public string Title { get; set; } = "";

    public int? OwnerId { get; set; }

    public int? ParentId { get; set; }

    public int Position { get; set; }
}

public sealed class TicketResource : Resource<Ticket, LabDbContext>
{
    protected override System.Linq.Expressions.Expression<Func<Ticket, object?>> Owner => t => t.OwnerId;

    protected override void Grid(Grid<Ticket> grid)
    {
        grid.Column(t => t.Title).Editable();
        grid.Column(t => t.OwnerId).Editable();
        grid.RowAction("shout", "Shout", async (ticket, context) =>
        {
            ticket.Title = ticket.Title.ToUpperInvariant();
            await context.Get<LabDbContext>().SaveChangesAsync();
            return PanelResult.Success("Done.");
        });
        grid.GridAction("mine", "Count", async context =>
            PanelResult.Dialog((await context.Owned(context.Get<LabDbContext>().Tickets, t => (long?)t.OwnerId).CountAsync()).ToString()));
    }

    protected override void Form(Form<Ticket> form)
    {
        form.Text(t => t.Title);
        form.Number(t => t.OwnerId);
    }
}

/// <summary>The same rows as a tree, without the change history.</summary>
public sealed class TicketTreeResource : Resource<Ticket, LabDbContext>
{
    protected override System.Linq.Expressions.Expression<Func<Ticket, object?>> Owner => t => t.OwnerId;

    protected override bool KeepsHistory => false;

    protected override void Tree(Tree<Ticket> tree) => tree.Title(t => t.Title).Order(t => t.Position);

    protected override void Form(Form<Ticket> form) => form.Text(t => t.Title);
}

public class LabDbContext(DbContextOptions<LabDbContext> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();

    public DbSet<Card> Cards => Set<Card>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Item>().HasIndex(i => i.Code).IsUnique();
        model.Entity<Item>().HasOne(i => i.Parent).WithMany(i => i.Children).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Total>().HasNoKey().ToView("Totals");
        model.Entity<Card>().HasIndex(c => c.Title).IsUnique();
        model.Entity<Card>().HasOne(c => c.Item).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Card>().HasMany(c => c.Related).WithMany();
        model.Entity<Card>().Property(c => c.Amount).HasPrecision(12, 2);
        model.Entity<Card>().Property(c => c.Version).IsConcurrencyToken();
        Json(model.Entity<Card>().Property(c => c.Extras));
        Json(model.Entity<Card>().Property(c => c.Address!));
        Json(model.Entity<Card>().Property(c => c.Steps));
    }

    private static void Json<TValue>(PropertyBuilder<TValue> property)
        where TValue : class, new() =>
        property.HasConversion(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            text => JsonSerializer.Deserialize<TValue>(text, (JsonSerializerOptions?)null) ?? new TValue(),
            new ValueComparer<TValue>(
                (a, b) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(b, (JsonSerializerOptions?)null),
                value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null).GetHashCode(),
                value => JsonSerializer.Deserialize<TValue>(JsonSerializer.Serialize(value, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)!));
}

/// <summary>A form with an input of each kind.</summary>
public sealed class CardResource : Resource<Card, LabDbContext>
{
    protected override void Grid(Grid<Card> grid) => grid.Column(c => c.Title);

    protected override void Form(Form<Card> form) => CardResourceForTests.Build(form);

    protected override Task SavingAsync(Card row, PanelContext context)
    {
        if (row.Title == "refuse")
        {
            throw new PanelRefusedException("Not this title.");
        }

        row.Version++;
        return Task.CompletedTask;
    }
}

/// <summary>The form of the cards, for the tests of the setup too.</summary>
public sealed class CardResourceForTests
{
    public void Describe(Form<Card> form) => Build(form);

    public static void Build(Form<Card> form)
    {
        form.Text(c => c.Title).Required().Unique();
        form.Email(c => c.Email).Confirmed();
        form.Url(c => c.Website);
        form.Color(c => c.Color);
        form.Password(c => c.Secret).Confirmed();
        form.Radio(c => c.Kind).When(CardKind.Video, video => video.Url(c => c.VideoUrl).Required());
        form.Currency(c => c.Amount).Range(0, 1000)
            .Validate((card, amount) => card.Active && amount == 0 ? "An active card needs an amount." : null);
        form.Rate(c => c.Stars);
        form.Year(c => c.Year).Default(2030);
        form.Month(c => c.Month);
        form.DateRange(c => c.StartsOn, c => c.EndsOn, "Dates");
        form.Datetime(c => c.MeetsAt);
        form.Time(c => c.Opens);
        form.Switch(c => c.Active).Default(true);
        form.Tags(c => c.Labels);
        form.List(c => c.Links);
        form.Checkbox(c => c.Days).Options((1, "Mon"), (2, "Tue"), (3, "Wed"));
        form.KeyValue(c => c.Extras);
        form.Image(c => c.Picture).Directory("cards");
        form.MultipleFile(c => c.Files).Accept("pdf", "txt");
        form.BelongsTo(c => c.Item, i => i.Code);
        form.BelongsToMany(c => c.Related, i => i.Code);
        form.HasMany(c => c.Lines, line =>
        {
            line.Text(l => l.Text).Required();
            line.Number(l => l.Quantity).Range(1, 99);
        });
        form.Embeds(c => c.Address, address =>
        {
            address.Text(a => a.City);
            address.Text(a => a.Zip);
        });
        form.Rows(c => c.Steps, step =>
        {
            step.Text(s => s.Name).Required();
            step.Number(s => s.Minutes);
        });
        form.Text(c => c.Origin).Readonly();
    }
}

public sealed class LabResource : Resource<Item, LabDbContext>
{
    protected override void Grid(Grid<Item> grid)
    {
        // An admin sees only what is not removed, and a request can hide more.
        grid.Query(items => items.Where(i => !i.IsRemoved));
        grid.Query((items, context) => context.User.UserName == "admin" ? items : items.Where(i => i.Code != "admin-only"));
        grid.Sortable(i => i.Rank);
        grid.Include(i => i.Children);

        grid.Column(i => i.Code).Sortable().Searchable().Editable();
        grid.Column(i => i.Parent!.Code).Sortable().Searchable();
        grid.Column(i => i.Note).Textarea().Limit(5);
        grid.Column(i => i.Markup).Html();
        grid.Column(i => i.Url).Link(i => i.Url);
        grid.Column(i => i.ApiKey).Secret();
        grid.Column(i => i.Level).Radio();
        grid.Column(i => i.Approved).Select();
        grid.Column(i => i.Weight).Editable().Suffix(" kg").TotalRow(total => new HtmlString($"<b>{total:0.0} kg</b>"));
        grid.Column(i => i.Due).Editable();
        grid.Column(i => i.Opens).Editable();
        grid.Column(i => i.Scores).Checkbox(new PanelOption(1, "One"), new PanelOption(2, "Two"));
        grid.Column("Family", i => i.Children.Count + " children").SortBy(i => i.Children.Count).Modal("Children", i => new HtmlString("<ul>" + string.Concat(i.Children.Select(c => $"<li>{c.Id}</li>")) + "</ul>"));
        grid.Column(i => i.ChangedBy).Display(i => i.ChangedBy is null ? "nobody <yet>" : new HtmlString($"<i>{i.ChangedBy}</i>"));

        grid.Filter(filter =>
        {
            filter.StartsWith(i => i.Code);
            filter.EndsWith(i => i.Note);
            filter.NotEqual(i => i.Approved);
            filter.NotIn(i => i.Level);
            filter.Above(i => i.Weight);
            filter.Below(i => i.Rank);
            filter.Equal(i => i.Due);
            filter.Month(i => i.DoneAt);
            filter.Time(i => i.Opens);
            filter.Equal(i => i.Parent!.Code).Hidden();
        });

        grid.RowAction("open", "Open", (item, _) => Task.FromResult(PanelResult.Redirect($"/admin/lab/items?q={item.Code}", "Opened."))).Confirm("Open it?").Danger();
        grid.BatchAction("refuse", "Refuse", (_, _) => throw new PanelRefusedException("Not today."));
        grid.GridAction<Import>("import", "Import", (import, context) => Task.FromResult(PanelResult.Dialog($"{import.Kind}/{import.Level}/{import.Text ?? "null"}/{import.Dry}/{context.User.UserName}")))
            .Options(i => i.Kind, ("a", "Kind A"), ("b", "Kind B"));

        grid.CreateUrl("/admin/lab/new").ShowUrl(i => $"https://example.com/{i.Id}").DisablePagination().FixHeader();
        grid.Footer((items, _) => Task.FromResult<object?>("Below & beyond"));
    }

    protected override async Task SavingAsync(Item row, PanelContext context)
    {
        if (row.Code == "forbidden")
        {
            throw new PanelRefusedException("This code is forbidden.");
        }

        // The row still knows its old values here.
        var old = (string)context.Get<LabDbContext>().Entry(row).Property(nameof(Item.Code)).OriginalValue!;
        row.ChangedBy = context.User.UserName + (old == row.Code ? "" : $" from {old}");
        await Task.CompletedTask;
    }

    protected override void Remove(LabDbContext database, IReadOnlyList<Item> rows)
    {
        foreach (var row in rows)
        {
            row.IsRemoved = true;
        }
    }
}

public sealed class Import
{
    [Required]
    public string Kind { get; set; } = "a";

    public Level Level { get; set; } = Level.High;

    [EmailAddress]
    public string? Text { get; set; }

    public bool Dry { get; set; }
}

/// <summary>No description: the fields of the entity show.</summary>
public sealed class PlainResource : Resource<Item, LabDbContext>
{
}

public sealed class ArrowResource : Resource<Item, LabDbContext>
{
    protected override void Grid(Grid<Item> grid)
    {
        grid.Column(i => i.Code);
        grid.Column(i => i.Rank).Orderable();
        grid.OrderBy(i => i.Rank);
        grid.DisableDelete().DisableExport().HideColumnSelector();
    }
}
