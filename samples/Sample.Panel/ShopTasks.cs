using Microsoft.EntityFrameworkCore;
using SuperAdmin.Panel.Extensions;

namespace Sample.Panel;

/// <summary>The scheduled tasks of the shop. What they write shows on the page Scheduling.</summary>
public static class ShopTasks
{
    public static async Task CountStockAsync(ScheduledTaskContext task)
    {
        var db = task.Services.GetRequiredService<ShopDbContext>();
        var count = await db.Products.CountAsync(task.Cancelled);
        var stock = await db.Products.SumAsync(p => p.Stock, task.Cancelled);
        await task.Output.WriteLineAsync($"{count} products with {stock} pieces in stock.");
    }

    public static async Task FindEmptyShelvesAsync(ScheduledTaskContext task)
    {
        var db = task.Services.GetRequiredService<ShopDbContext>();
        var names = await db.Products.Where(p => p.Stock == 0).OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(task.Cancelled);
        foreach (var name in names)
        {
            await task.Output.WriteLineAsync(name);
        }

        // Shows in the log viewer too.
        task.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Shop.Stock").LogWarning("{Count} products are sold out", names.Count);
    }
}
