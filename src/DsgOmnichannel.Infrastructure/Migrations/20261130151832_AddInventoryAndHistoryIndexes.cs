using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DsgOmnichannel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryAndHistoryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_StoreInventories_StoreId_ProductId",
                table: "StoreInventories",
                columns: new[] { "StoreId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderStatusHistory_OrderId",
                table: "OrderStatusHistory",
                column: "OrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StoreInventories_StoreId_ProductId",
                table: "StoreInventories");

            migrationBuilder.DropIndex(
                name: "IX_OrderStatusHistory_OrderId",
                table: "OrderStatusHistory");
        }
    }
}
