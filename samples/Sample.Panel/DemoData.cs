using Microsoft.EntityFrameworkCore;

namespace Sample.Panel;

/// <summary>Sample-only rows. The same every time, so tests can count on them.</summary>
public static class DemoData
{
    public static async Task EnsureAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        await shop.Database.EnsureCreatedAsync();
        if (await shop.Products.AnyAsync())
        {
            return;
        }

        var categories = new[] { "Books", "Lamps", "Mugs", "Bags" }.Select((name, i) => new Category { Name = name, Position = i + 1 }).ToArray();
        var tags = new[] { "New", "Sale", "Handmade" }.Select(name => new Tag { Name = name }).ToArray();
        string[] adjectives = { "Small", "Large", "Blue", "Classic", "Travel", "Quiet" };
        string[] photos = { "book.svg", "lamp.svg", "mug.svg", "bag.svg" };
        for (var i = 1; i <= 24; i++)
        {
            var kind = (i - 1) % 4;
            var status = (ProductStatus)(i % 3);
            shop.Products.Add(new Product
            {
                Name = $"{adjectives[(i - 1) % 6]} {categories[kind].Name[..^1].ToLowerInvariant()} {i}",
                Sku = $"SA-{1000 + i}",
                Description = $"Product number {i} of the demo shop.",
                Price = i % 7 == 0 ? 0 : 4.5m + i,
                Stock = i % 5 == 0 ? 0 : i,
                Status = status,
                Published = status == ProductStatus.Published,
                Featured = i % 6 == 0,
                Category = i == 24 ? null : categories[kind],
                Tags = tags.Where((_, t) => (i + t) % 3 == 0).ToList(),
                Photo = photos[kind],
                Sizes = i % 2 == 0 ? new List<string> { "S", "M" } : new List<string>(),
                Details = $$"""{"color":"{{(i % 2 == 0 ? "red" : "green")}}","weight":{{i * 10}}}""",
                ManualBytes = i * 150_000L,
                Popularity = i * 4,
                CreatedAt = new DateTime(2026, 1, 1, 9, 30, 0, DateTimeKind.Utc).AddDays(i),
                ReleasedOn = i % 3 == 0 ? new DateOnly(2026, 2, 1).AddDays(i) : null,
                Position = i,
            });
        }

        await shop.SaveChangesAsync();

        // Categories below categories, for the tree.
        shop.Categories.AddRange(
            new Category { Name = "Novels", ParentId = categories[0].Id, Position = 1 },
            new Category { Name = "Comics", ParentId = categories[0].Id, Position = 2 },
            new Category { Name = "Desk lamps", ParentId = categories[1].Id, Position = 1 });
        foreach (var product in await shop.Products.OrderBy(p => p.Id).Take(3).ToListAsync())
        {
            shop.Prices.AddRange(
                new Price { ProductId = product.Id, Currency = "EUR", Amount = product.Price },
                new Price { ProductId = product.Id, Currency = "BDT", Amount = product.Price * 130 });
            shop.Variants.AddRange(
                new Variant { ProductId = product.Id, Sku = product.Sku + "-R", Color = "Red", Stock = 3 },
                new Variant { ProductId = product.Id, Sku = product.Sku + "-B", Color = "Blue", Price = product.Price + 1, Stock = 1 });
        }

        shop.Campaigns.AddRange(
            new Campaign
            {
                Name = "Summer sale", Channel = Channel.Email, Subject = "20% off lamps", Active = true, Rating = 4,
                StartsOn = new DateOnly(2026, 6, 1), EndsOn = new DateOnly(2026, 6, 30), SendAt = new TimeOnly(9, 0),
                Regions = { "dhaka", "sylhet" }, Keywords = { "sale", "lamps" }, Tracking = { ["utm_source"] = "newsletter" },
                Audience = new Audience { AgeFrom = 18, City = "Dhaka" }, Stages = { new Stage { Name = "Teaser", Days = 3 }, new Stage { Name = "Launch", Days = 0 } },
            },
            new Campaign { Name = "New mugs", Channel = Channel.Push, Icon = "icon-star" });
        await shop.SaveChangesAsync();
    }
}
