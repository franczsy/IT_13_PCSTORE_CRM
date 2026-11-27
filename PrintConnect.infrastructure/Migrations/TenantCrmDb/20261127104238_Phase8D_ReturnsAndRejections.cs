using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrintConnect.infrastructure.Migrations.TenantCrmDb
{
    /// <inheritdoc />
    public partial class Phase8D_ReturnsAndRejections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderItemReturnBalances",
                columns: table => new
                {
                    OrderItemId = table.Column<int>(type: "int", nullable: false),
                    EligibleQuantity = table.Column<int>(type: "int", nullable: false),
                    ReturnedQuantity = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderItemReturnBalances", x => x.OrderItemId);
                    table.CheckConstraint("CK_OrderItemReturnBalances_Range", "[EligibleQuantity] >= 0 AND [ReturnedQuantity] >= 0 AND [ReturnedQuantity] <= [EligibleQuantity]");
                    table.ForeignKey(
                        name: "FK_OrderItemReturnBalances_OrderItems_OrderItemId",
                        column: x => x.OrderItemId,
                        principalTable: "OrderItems",
                        principalColumn: "OrderItemId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderStatusHistory",
                columns: table => new
                {
                    OrderStatusHistoryId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    FromStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ToStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    StockEffect = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ChangedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    ChangedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ChangedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderStatusHistory", x => x.OrderStatusHistoryId);
                    table.ForeignKey(
                        name: "FK_OrderStatusHistory_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "OrderId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesReturns",
                columns: table => new
                {
                    SalesReturnId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReturnNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, computedColumnSql: "CONCAT('RET-', RIGHT(CONCAT('000000', [SalesReturnId]), 6))", stored: true),
                    OrderId = table.Column<int>(type: "int", nullable: false),
                    ReturnType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    SellingBranchId = table.Column<int>(type: "int", nullable: false),
                    ReceivingBranchId = table.Column<int>(type: "int", nullable: true),
                    ClientRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    RequestedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    RequestedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReceivedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ReceivedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CancelledByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesReturns", x => x.SalesReturnId);
                    table.CheckConstraint("CK_SalesReturns_Status", "[Status] IN ('AwaitingReceipt','Received','Inspected','Completed','Cancelled')");
                    table.CheckConstraint("CK_SalesReturns_Type", "[ReturnType] IN ('CustomerReturn','DeliveryRejection')");
                    table.ForeignKey(
                        name: "FK_SalesReturns_Branches_ReceivingBranchId",
                        column: x => x.ReceivingBranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReturns_Branches_SellingBranchId",
                        column: x => x.SellingBranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReturns_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "OrderId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesReturnItems",
                columns: table => new
                {
                    SalesReturnItemId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SalesReturnId = table.Column<int>(type: "int", nullable: false),
                    OrderItemId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitPriceSnapshot = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    InspectedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesReturnItems", x => x.SalesReturnItemId);
                    table.CheckConstraint("CK_SalesReturnItems_Quantity_Positive", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_SalesReturnItems_OrderItems_OrderItemId",
                        column: x => x.OrderItemId,
                        principalTable: "OrderItems",
                        principalColumn: "OrderItemId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReturnItems_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReturnItems_SalesReturns_SalesReturnId",
                        column: x => x.SalesReturnId,
                        principalTable: "SalesReturns",
                        principalColumn: "SalesReturnId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReturnInspections",
                columns: table => new
                {
                    ReturnInspectionId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SalesReturnItemId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Condition = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Disposition = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    InspectedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    InspectedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    InspectedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnInspections", x => x.ReturnInspectionId);
                    table.CheckConstraint("CK_ReturnInspections_Condition", "[Condition] IN ('Resellable','Defective')");
                    table.CheckConstraint("CK_ReturnInspections_Disposition", "[Disposition] IN ('AwaitingDecision','Restocked','Quarantined','SupplierReturned','Repaired','WrittenOff')");
                    table.CheckConstraint("CK_ReturnInspections_Quantity_Positive", "[Quantity] > 0");
                    table.CheckConstraint("CK_ReturnInspections_RestockResellable", "[Disposition] <> 'Restocked' OR [Condition] = 'Resellable'");
                    table.ForeignKey(
                        name: "FK_ReturnInspections_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnInspections_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnInspections_SalesReturnItems_SalesReturnItemId",
                        column: x => x.SalesReturnItemId,
                        principalTable: "SalesReturnItems",
                        principalColumn: "SalesReturnItemId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReturnDispositions",
                columns: table => new
                {
                    ReturnDispositionId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReturnInspectionId = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    FromDisposition = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ToDisposition = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SupplierId = table.Column<int>(type: "int", nullable: true),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    DecidedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnDispositions", x => x.ReturnDispositionId);
                    table.ForeignKey(
                        name: "FK_ReturnDispositions_ReturnInspections_ReturnInspectionId",
                        column: x => x.ReturnInspectionId,
                        principalTable: "ReturnInspections",
                        principalColumn: "ReturnInspectionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnDispositions_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "SupplierId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderStatusHistory_OrderId",
                table: "OrderStatusHistory",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnDispositions_ReturnInspectionId",
                table: "ReturnDispositions",
                column: "ReturnInspectionId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnDispositions_SupplierId",
                table: "ReturnDispositions",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnInspections_BranchId",
                table: "ReturnInspections",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnInspections_Disposition",
                table: "ReturnInspections",
                column: "Disposition");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnInspections_ProductId",
                table: "ReturnInspections",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnInspections_SalesReturnItemId",
                table: "ReturnInspections",
                column: "SalesReturnItemId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturnItems_OrderItemId",
                table: "SalesReturnItems",
                column: "OrderItemId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturnItems_ProductId",
                table: "SalesReturnItems",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturnItems_SalesReturnId_OrderItemId",
                table: "SalesReturnItems",
                columns: new[] { "SalesReturnId", "OrderItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_ClientRequestId",
                table: "SalesReturns",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_OrderId",
                table: "SalesReturns",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_ReceivingBranchId",
                table: "SalesReturns",
                column: "ReceivingBranchId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_SellingBranchId",
                table: "SalesReturns",
                column: "SellingBranchId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_Status",
                table: "SalesReturns",
                column: "Status");

            // Phase 8D: decision log and order status history are append-only (corrections are new rows).
            migrationBuilder.Sql(@"
EXEC(N'CREATE TRIGGER dbo.TR_ReturnDispositions_AppendOnly ON dbo.ReturnDispositions INSTEAD OF UPDATE, DELETE AS
BEGIN SET NOCOUNT ON; THROW 51090, ''ReturnDispositions is append-only.'', 1; END;');");
            migrationBuilder.Sql(@"
EXEC(N'CREATE TRIGGER dbo.TR_OrderStatusHistory_AppendOnly ON dbo.OrderStatusHistory INSTEAD OF UPDATE, DELETE AS
BEGIN SET NOCOUNT ON; THROW 51091, ''OrderStatusHistory is append-only.'', 1; END;');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderItemReturnBalances");

            migrationBuilder.DropTable(
                name: "OrderStatusHistory");

            migrationBuilder.DropTable(
                name: "ReturnDispositions");

            migrationBuilder.DropTable(
                name: "ReturnInspections");

            migrationBuilder.DropTable(
                name: "SalesReturnItems");

            migrationBuilder.DropTable(
                name: "SalesReturns");
        }
    }
}
