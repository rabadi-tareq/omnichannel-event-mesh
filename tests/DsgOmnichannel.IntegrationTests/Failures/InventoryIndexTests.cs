using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Verifies the unique (StoreId, ProductId) index on StoreInventory so duplicate
/// inventory rows cannot be created (SRS Known Gap #3).
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class InventoryIndexTests(ApiFactory factory)
{
    [Fact]
    public async Task StoreInventory_WhenDuplicateStoreAndProduct_InsertFailsWithUniqueConstraint()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(factory.ConnectionString)
            .Options;

        await using var db = new ApplicationDbContext(options);
        db.StoreInventories.Add(new StoreInventory { StoreId = "STORE-X01", ProductId = "PROD-X01", Quantity = 1 });
        await db.SaveChangesAsync();

        db.StoreInventories.Add(new StoreInventory { StoreId = "STORE-X01", ProductId = "PROD-X01", Quantity = 2 });
        var act = () => db.SaveChangesAsync();

        var ex = await act.Should().ThrowAsync<DbUpdateException>();
        ex.WithInnerException<SqlException>().Which.Number.Should().BeOneOf(2601, 2627);
    }
}
