using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Sample.Panel;

public enum ProductStatus
{
    Draft,

    [Display(Name = "In review")]
    Review,

    Published,
}

public sealed class Category
{
    public int Id { get; set; }

    [Required, StringLength(60)]
    public string Name { get; set; } = "";

    /// <summary>The category above this one in the tree, or null at the top.</summary>
    public int? ParentId { get; set; }

    /// <summary>The place among the categories with the same parent.</summary>
    public int Position { get; set; }

    public List<Product> Products { get; set; } = new();
}

public sealed class Tag
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public List<Product> Products { get; set; } = new();
}

public sealed class Product
{
    public int Id { get; set; }

    [StringLength(80, MinimumLength = 3)]
    public string Name { get; set; } = "";

    [Display(Name = "SKU")]
    public string Sku { get; set; } = "";

    public string? Description { get; set; }

    [Range(0, 100000)]
    public decimal Price { get; set; }

    public int Stock { get; set; }

    public ProductStatus Status { get; set; }

    public bool Published { get; set; }

    public bool Featured { get; set; }

    public int? CategoryId { get; set; }

    public Category? Category { get; set; }

    public List<Tag> Tags { get; set; } = new();

    /// <summary>File name in <c>wwwroot/uploads</c>.</summary>
    public string? Photo { get; set; }

    public List<string> Sizes { get; set; } = new();

    /// <summary>JSON, such as <c>{"color":"red"}</c>.</summary>
    public string? Details { get; set; }

    public long ManualBytes { get; set; }

    /// <summary>From 0 to 100.</summary>
    public int Popularity { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateOnly? ReleasedOn { get; set; }

    /// <summary>The order of the products on the website.</summary>
    public int Position { get; set; }

    public List<Variant> Variants { get; set; } = new();
}

/// <summary>A size or a colour of a product, with a stock of its own.</summary>
public sealed class Variant
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public Product? Product { get; set; }

    [Display(Name = "SKU"), StringLength(40)]
    public string Sku { get; set; } = "";

    [StringLength(30)]
    public string? Color { get; set; }

    public decimal? Price { get; set; }

    public int Stock { get; set; }
}

/// <summary>A row with a key of two columns.</summary>
public sealed class Price
{
    public int ProductId { get; set; }

    public Product? Product { get; set; }

    [StringLength(3)]
    public string Currency { get; set; } = "";

    public decimal Amount { get; set; }
}

public enum Channel
{
    Email,
    [Display(Name = "SMS")]
    Sms,
    Push,
}

/// <summary>A message to customers. Its form shows most kinds of inputs.</summary>
public sealed class Campaign
{
    public int Id { get; set; }

    [StringLength(80)]
    public string Name { get; set; } = "";

    public Channel Channel { get; set; }

    [StringLength(120)]
    public string? Subject { get; set; }

    [StringLength(500)]
    public string? Text { get; set; }

    [StringLength(7)]
    public string Color { get; set; } = "#0d6efd";

    [StringLength(60)]
    public string Icon { get; set; } = "icon-bullhorn";

    public int? Rating { get; set; }

    public bool Active { get; set; }

    public DateOnly? StartsOn { get; set; }

    public DateOnly? EndsOn { get; set; }

    public TimeOnly? SendAt { get; set; }

    [StringLength(7)]
    public string? Month { get; set; }

    public List<string> Regions { get; set; } = new();

    public List<string> Keywords { get; set; } = new();

    public List<string> Links { get; set; } = new();

    /// <summary>Kept as JSON.</summary>
    public Dictionary<string, string> Tracking { get; set; } = new();

    /// <summary>Kept as JSON.</summary>
    public Audience Audience { get; set; } = new();

    /// <summary>Kept as JSON.</summary>
    public List<Stage> Stages { get; set; } = new();

    /// <summary>The admin user whose campaign it is.</summary>
    public int? OwnerId { get; set; }
}

public sealed class Audience
{
    public int? AgeFrom { get; set; }

    public int? AgeTo { get; set; }

    public string? City { get; set; }
}

public sealed class Stage
{
    public string Name { get; set; } = "";

    public int Days { get; set; }
}

public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<Price> Prices => Set<Price>();

    public DbSet<Variant> Variants => Set<Variant>();

    public DbSet<Campaign> Campaigns => Set<Campaign>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Category>().HasMany(c => c.Products).WithOne(p => p.Category).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Product>().Property(p => p.Price).HasPrecision(12, 2);
        model.Entity<Price>().HasKey(p => new { p.ProductId, p.Currency });
        model.Entity<Price>().Property(p => p.Amount).HasPrecision(12, 2);
        model.Entity<Variant>().Property(v => v.Price).HasPrecision(12, 2);
        Json(model.Entity<Campaign>().Property(c => c.Tracking));
        Json(model.Entity<Campaign>().Property(c => c.Audience));
        Json(model.Entity<Campaign>().Property(c => c.Stages));
    }

    /// <summary>Keeps a value as JSON text, which every database can hold.</summary>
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
