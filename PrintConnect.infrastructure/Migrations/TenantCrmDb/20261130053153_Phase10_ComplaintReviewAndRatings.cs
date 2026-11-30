using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrintConnect.infrastructure.Migrations.TenantCrmDb
{
    /// <inheritdoc />
    public partial class Phase10_ComplaintReviewAndRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Rating",
                table: "Inquiries",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAt",
                table: "Complaints",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpdatedByName",
                table: "Complaints",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Inquiries_Rating",
                table: "Inquiries",
                sql: "[Rating] IS NULL OR ([Rating] >= 1 AND [Rating] <= 5)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Inquiries_Rating",
                table: "Inquiries");

            migrationBuilder.DropColumn(
                name: "Rating",
                table: "Inquiries");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "Complaints");

            migrationBuilder.DropColumn(
                name: "UpdatedByName",
                table: "Complaints");
        }
    }
}
