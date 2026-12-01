using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DsgOmnichannel.Api.Startup;

internal static class ApiDatabaseBootstrapExtensions
{
    /// <summary>
    /// In Development, applies EF Core migrations and seeds demo inventory for STORE-001 when
    /// the inventory table is empty. Only the API migrates; the Worker never does.
    /// </summary>
    internal static async Task<WebApplication> UseApiDatabaseBootstrapAsync(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!app.Environment.IsDevelopment())
        {
            return app;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Database.MigrateAsync();

        if (!await db.StoreInventories.AnyAsync())
        {
            db.StoreInventories.AddRange(
                new StoreInventory { StoreId = "STORE-001", ProductId = "Men's Shoes", Quantity = 20 },
                new StoreInventory { StoreId = "STORE-001", ProductId = "Women's Shoes", Quantity = 20 },
                new StoreInventory { StoreId = "STORE-001", ProductId = "Running Socks", Quantity = 50 });

            await db.SaveChangesAsync();
        }

        return app;
    }
}
