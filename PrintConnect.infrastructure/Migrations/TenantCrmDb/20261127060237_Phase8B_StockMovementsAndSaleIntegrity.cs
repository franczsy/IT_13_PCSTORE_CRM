using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrintConnect.infrastructure.Migrations.TenantCrmDb
{
    /// <inheritdoc />
    public partial class Phase8B_StockMovementsAndSaleIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Phase 8B pre-flight: refuse to run (whole migration rolls back) if existing data would violate
            // the new unique index / non-negative rule. Nothing is merged or "fixed" automatically.
            migrationBuilder.Sql(@"
SET XACT_ABORT ON;
IF EXISTS (SELECT 1 FROM dbo.Inventories GROUP BY ProductId HAVING COUNT(*) > 1)
    THROW 51081, 'Phase8B pre-flight: duplicate Inventories rows per ProductId exist. Resolve manually before migrating.', 1;
IF EXISTS (SELECT 1 FROM dbo.Inventories WHERE QuantityOnHand < 0)
    THROW 51081, 'Phase8B pre-flight: negative QuantityOnHand exists. Resolve manually before migrating.', 1;");

            migrationBuilder.DropIndex(
                name: "IX_Inventories_ProductId",
                table: "Inventories");

            migrationBuilder.AddColumn<Guid>(
                name: "ClientRequestId",
                table: "Orders",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StockMovements",
                columns: table => new
                {
                    StockMovementId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: true),
                    Bucket = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    MovementType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    QuantityChange = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    QuantityBefore = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    QuantityAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MovementGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    SourceId = table.Column<int>(type: "int", nullable: true),
                    OrderId = table.Column<int>(type: "int", nullable: true),
                    PerformedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    PerformedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockMovements", x => x.StockMovementId);
                    table.CheckConstraint("CK_StockMovements_Balance", "[QuantityAfter] = [QuantityBefore] + [QuantityChange]");
                    table.CheckConstraint("CK_StockMovements_NonNegative", "[QuantityBefore] >= 0 AND [QuantityAfter] >= 0");
                    table.CheckConstraint("CK_StockMovements_QuantityChange_NonZero", "[QuantityChange] <> 0");
                    table.ForeignKey(
                        name: "FK_StockMovements_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "OrderId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_ClientRequestId",
                table: "Orders",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Inventories_ProductId",
                table: "Inventories",
                column: "ProductId",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Inventories_QuantityOnHand_NonNegative",
                table: "Inventories",
                sql: "[QuantityOnHand] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_MovementGroupId",
                table: "StockMovements",
                column: "MovementGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_OrderId",
                table: "StockMovements",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_ProductId_OccurredAt",
                table: "StockMovements",
                columns: new[] { "ProductId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "UX_StockMovements_Source",
                table: "StockMovements",
                columns: new[] { "SourceType", "SourceId", "MovementType", "Bucket" },
                unique: true,
                filter: "[SourceId] IS NOT NULL");

            // Append-only ledger (EXEC: CREATE TRIGGER must start its own batch inside the idempotent script).
            migrationBuilder.Sql(@"
EXEC(N'CREATE TRIGGER dbo.TR_StockMovements_AppendOnly
ON dbo.StockMovements
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51082, ''StockMovements is append-only; record a correcting movement instead.'', 1;
END;');");

            // Opening balances: one movement per existing inventory row with stock, so that for every product
            //   Inventories.QuantityOnHand = SUM(StockMovements.QuantityChange WHERE Bucket = 'Available').
            // Reads Inventories only; no existing row is modified. Historical orders are NOT deducted.
            migrationBuilder.Sql(@"
DECLARE @group uniqueidentifier = NEWID();
INSERT INTO dbo.StockMovements
    (OccurredAt, ProductId, BranchId, Bucket, MovementType, QuantityChange, QuantityBefore, QuantityAfter,
     MovementGroupId, SourceType, SourceId, OrderId, PerformedByUserId, PerformedByName, Reason)
SELECT SYSUTCDATETIME(), i.ProductId, NULL, N'Available', N'OpeningBalance', i.QuantityOnHand, 0, i.QuantityOnHand,
       @group, N'Migration', i.InventoryId, NULL, NULL, N'Phase 8B migration',
       N'Opening balance from existing Inventories.QuantityOnHand'
FROM dbo.Inventories i
WHERE i.QuantityOnHand > 0;

IF EXISTS (
    SELECT 1
    FROM dbo.Inventories i
    LEFT JOIN (SELECT ProductId, SUM(QuantityChange) AS Total
               FROM dbo.StockMovements WHERE Bucket = N'Available' GROUP BY ProductId) m ON m.ProductId = i.ProductId
    WHERE i.QuantityOnHand <> ISNULL(m.Total, 0))
    THROW 51083, 'Phase8B verification failed: opening balances do not match Inventories.QuantityOnHand.', 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // WARNING: dropping StockMovements discards the movement history (export it first).
            // Inventories.QuantityOnHand keeps its CURRENT values (they reflect real sales). Orders keep their rows;
            // only the ClientRequestId column is removed.
            migrationBuilder.DropTable(
                name: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_Orders_ClientRequestId",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Inventories_ProductId",
                table: "Inventories");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Inventories_QuantityOnHand_NonNegative",
                table: "Inventories");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "Orders");

            migrationBuilder.CreateIndex(
                name: "IX_Inventories_ProductId",
                table: "Inventories",
                column: "ProductId");
        }
    }
}
