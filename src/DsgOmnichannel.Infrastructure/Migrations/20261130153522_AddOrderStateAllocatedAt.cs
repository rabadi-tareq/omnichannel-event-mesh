using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DsgOmnichannel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderStateAllocatedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AllocatedAt",
                schema: "dbo",
                table: "OrderState",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllocatedAt",
                schema: "dbo",
                table: "OrderState");
        }
    }
}
