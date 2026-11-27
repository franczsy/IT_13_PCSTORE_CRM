using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrintConnect.infrastructure.Migrations.TenantCrmDb
{
    /// <inheritdoc />
    public partial class Phase8C_BranchesAndTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Phase 8C pre-flight: the Stage B ledger must reconcile with Inventories before stock is split by branch.
            // If it does not (e.g. stock was edited by an older build), stop: nothing is "fixed" automatically.
            migrationBuilder.Sql(@"
SET XACT_ABORT ON;
IF EXISTS (
    SELECT 1 FROM dbo.Inventories i
    LEFT JOIN (SELECT ProductId, SUM(QuantityChange) AS Total FROM dbo.StockMovements
               WHERE Bucket = N'Available' GROUP BY ProductId) m ON m.ProductId = i.ProductId
    WHERE i.QuantityOnHand <> ISNULL(m.Total, 0))
    THROW 51084, 'Phase8C pre-flight: StockMovements do not reconcile with Inventories. Investigate before migrating.', 1;
IF EXISTS (SELECT 1 FROM dbo.StockMovements m WHERE NOT EXISTS (SELECT 1 FROM dbo.Inventories i WHERE i.ProductId = m.ProductId))
    THROW 51084, 'Phase8C pre-flight: StockMovements reference products without an Inventories row.', 1;");

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "Orders",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Branches",
                columns: table => new
                {
                    BranchId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BranchCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    BranchName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    UpdatedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Branches", x => x.BranchId);
                });

            migrationBuilder.CreateTable(
                name: "BranchInventories",
                columns: table => new
                {
                    BranchInventoryId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Bucket = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchInventories", x => x.BranchInventoryId);
                    table.CheckConstraint("CK_BranchInventories_Quantity_NonNegative", "[Quantity] >= 0");
                    table.ForeignKey(
                        name: "FK_BranchInventories_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BranchInventories_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockTransfers",
                columns: table => new
                {
                    StockTransferId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TransferNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, computedColumnSql: "CONCAT('TRF-', RIGHT(CONCAT('000000', [StockTransferId]), 6))", stored: true),
                    FromBranchId = table.Column<int>(type: "int", nullable: false),
                    ToBranchId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ClientRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CreatedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockTransfers", x => x.StockTransferId);
                    table.CheckConstraint("CK_StockTransfers_DifferentBranches", "[FromBranchId] <> [ToBranchId]");
                    table.ForeignKey(
                        name: "FK_StockTransfers_Branches_FromBranchId",
                        column: x => x.FromBranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockTransfers_Branches_ToBranchId",
                        column: x => x.ToBranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockTransferItems",
                columns: table => new
                {
                    StockTransferItemId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StockTransferId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockTransferItems", x => x.StockTransferItemId);
                    table.CheckConstraint("CK_StockTransferItems_Quantity_Positive", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_StockTransferItems_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockTransferItems_StockTransfers_StockTransferId",
                        column: x => x.StockTransferId,
                        principalTable: "StockTransfers",
                        principalColumn: "StockTransferId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_BranchId",
                table: "StockMovements",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchId",
                table: "Orders",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_BranchCode",
                table: "Branches",
                column: "BranchCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BranchInventories_BranchId_ProductId_Bucket",
                table: "BranchInventories",
                columns: new[] { "BranchId", "ProductId", "Bucket" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BranchInventories_ProductId_Bucket",
                table: "BranchInventories",
                columns: new[] { "ProductId", "Bucket" });

            migrationBuilder.CreateIndex(
                name: "IX_StockTransferItems_ProductId",
                table: "StockTransferItems",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransferItems_StockTransferId_ProductId",
                table: "StockTransferItems",
                columns: new[] { "StockTransferId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_ClientRequestId",
                table: "StockTransfers",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_CreatedAt",
                table: "StockTransfers",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_FromBranchId",
                table: "StockTransfers",
                column: "FromBranchId");

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_ToBranchId",
                table: "StockTransfers",
                column: "ToBranchId");

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_Branches_BranchId",
                table: "Orders",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "BranchId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockMovements_Branches_BranchId",
                table: "StockMovements",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "BranchId",
                onDelete: ReferentialAction.Restrict);

            // MAIN branch with the fixed ID 1 (BranchDefaults.MainBranchId). Existing ledger rows with
            // BranchId NULL (recorded before branches existed) belong to MAIN; they are NOT rewritten,
            // and no new opening balances are written (the Stage B ones remain the baseline).
            migrationBuilder.Sql(@"
EXEC(N'SET IDENTITY_INSERT dbo.Branches ON;
INSERT INTO dbo.Branches (BranchId, BranchCode, BranchName, Address, IsActive, CreatedAt, UpdatedAt, UpdatedByName)
VALUES (1, N''MAIN'', N''Main Branch'', NULL, 1, SYSUTCDATETIME(), SYSUTCDATETIME(), N''Phase 8C migration'');
SET IDENTITY_INSERT dbo.Branches OFF;');");

            // Current stock moves into MAIN: one BranchInventories row per existing Inventories row.
            // Inventories is only READ; company totals are unchanged by construction and verified below.
            migrationBuilder.Sql(@"
INSERT INTO dbo.BranchInventories (BranchId, ProductId, Bucket, Quantity, UpdatedAt)
SELECT 1, i.ProductId, N'Available', i.QuantityOnHand, SYSUTCDATETIME()
FROM dbo.Inventories i;

IF (SELECT ISNULL(SUM(QuantityOnHand), 0) FROM dbo.Inventories)
   <> (SELECT ISNULL(SUM(Quantity), 0) FROM dbo.BranchInventories WHERE Bucket = N'Available')
    THROW 51085, 'Phase8C verification failed: company stock total differs from branch stock total.', 1;

IF EXISTS (
    SELECT 1 FROM dbo.Inventories i
    LEFT JOIN dbo.BranchInventories b ON b.ProductId = i.ProductId AND b.BranchId = 1 AND b.Bucket = N'Available'
    WHERE b.Quantity IS NULL OR b.Quantity <> i.QuantityOnHand)
    THROW 51085, 'Phase8C verification failed: MAIN branch stock differs from Inventories for at least one product.', 1;

IF EXISTS (
    SELECT 1 FROM dbo.BranchInventories b
    LEFT JOIN (SELECT ISNULL(BranchId, 1) AS BranchId, ProductId, Bucket, SUM(QuantityChange) AS Total
               FROM dbo.StockMovements GROUP BY ISNULL(BranchId, 1), ProductId, Bucket) m
           ON m.BranchId = b.BranchId AND m.ProductId = b.ProductId AND m.Bucket = b.Bucket
    WHERE b.Quantity <> ISNULL(m.Total, 0))
    THROW 51085, 'Phase8C verification failed: branch stock does not reconcile with the movement ledger.', 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // WARNING: removes branches, per-branch balances and transfer records (export first).
            // Inventories (company totals), Orders and the StockMovements history are kept; ledger rows written
            // after Phase 8C keep their BranchId values but lose the foreign key.
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_Branches_BranchId",
                table: "Orders");

            migrationBuilder.DropForeignKey(
                name: "FK_StockMovements_Branches_BranchId",
                table: "StockMovements");

            migrationBuilder.DropTable(
                name: "BranchInventories");

            migrationBuilder.DropTable(
                name: "StockTransferItems");

            migrationBuilder.DropTable(
                name: "StockTransfers");

            migrationBuilder.DropTable(
                name: "Branches");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_BranchId",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_Orders_BranchId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "Orders");
        }
    }
}
