using System.ComponentModel.DataAnnotations;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DsgOmnichannel.Api.Controllers;

[ApiController]
[Route("api/inventory")]
public class InventoryController(ApplicationDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var items = await dbContext.StoreInventories
            .OrderBy(i => i.ProductId)
            .Select(i => new InventoryItemResponse(i.Id, i.StoreId, i.ProductId, i.Quantity))
            .ToListAsync(cancellationToken);

        return Ok(items);
    }

    [HttpPost]
    public async Task<IActionResult> Upsert([FromBody] UpsertInventoryRequest request, CancellationToken cancellationToken)
    {
        var existing = await dbContext.StoreInventories
            .FirstOrDefaultAsync(i => i.StoreId == request.StoreId && i.ProductId == request.ProductId, cancellationToken);

        if (existing is not null)
        {
            existing.Quantity = request.Quantity;
            return await SaveAsync(
                () => Ok(new InventoryItemResponse(existing.Id, existing.StoreId, existing.ProductId, existing.Quantity)),
                cancellationToken);
        }

        var item = new StoreInventory
        {
            StoreId = request.StoreId,
            ProductId = request.ProductId,
            Quantity = request.Quantity
        };

        dbContext.StoreInventories.Add(item);
        return await SaveAsync(
            () => Created($"/api/inventory/{item.Id}", new InventoryItemResponse(item.Id, item.StoreId, item.ProductId, item.Quantity)),
            cancellationToken);
    }

    [HttpPatch("{id:guid}/quantity")]
    public async Task<IActionResult> UpdateQuantity(Guid id, [FromBody] UpdateQuantityRequest request, CancellationToken cancellationToken)
    {
        var item = await dbContext.StoreInventories.FindAsync([id], cancellationToken);
        if (item is null)
            return NotFound();

        item.Quantity = request.Quantity;
        return await SaveAsync(
            () => Ok(new InventoryItemResponse(item.Id, item.StoreId, item.ProductId, item.Quantity)),
            cancellationToken);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var item = await dbContext.StoreInventories.FindAsync([id], cancellationToken);
        if (item is null)
            return NotFound();

        var hasActiveOrders = await dbContext.Orders.AnyAsync(o =>
            o.ProductId == item.ProductId && o.StoreId == item.StoreId &&
            (o.Status == OrderStatus.Submitted || o.Status == OrderStatus.Allocated),
            cancellationToken);

        if (hasActiveOrders)
            return Conflict(new { error = $"Cannot delete '{item.ProductId}': active orders still reference it." });

        dbContext.StoreInventories.Remove(item);
        return await SaveAsync(NoContent, cancellationToken);
    }

    private async Task<IActionResult> SaveAsync(Func<IActionResult> onSuccess, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return onSuccess();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { error = "The inventory item was modified by another process. Reload and try again." });
        }
    }
}

public record InventoryItemResponse(Guid Id, string StoreId, string ProductId, int Quantity);

public class UpsertInventoryRequest
{
    public string StoreId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    [Range(0, int.MaxValue)]
    public int Quantity { get; set; }
}

public class UpdateQuantityRequest
{
    [Range(0, int.MaxValue)]
    public int Quantity { get; set; }
}
