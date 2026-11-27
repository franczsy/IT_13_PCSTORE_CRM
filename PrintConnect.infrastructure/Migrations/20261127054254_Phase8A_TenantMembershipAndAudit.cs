using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrintConnect.infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Phase8A_TenantMembershipAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompanyUsers",
                columns: table => new
                {
                    CompanyUserId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    DeactivatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeactivatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyUsers", x => x.CompanyUserId);
                    table.ForeignKey(
                        name: "FK_CompanyUsers_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CompanyUsers_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "CompanyId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlatformAuditLogs",
                columns: table => new
                {
                    PlatformAuditLogId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    ActorUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ActorEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TargetType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    TargetId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CompanyId = table.Column<int>(type: "int", nullable: true),
                    Succeeded = table.Column<bool>(type: "bit", nullable: false),
                    DetailsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IpAddress = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAuditLogs", x => x.PlatformAuditLogId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyUsers_CompanyId",
                table: "CompanyUsers",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyUsers_UserId",
                table: "CompanyUsers",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditLogs_CompanyId_OccurredAt",
                table: "PlatformAuditLogs",
                columns: new[] { "CompanyId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditLogs_OccurredAt",
                table: "PlatformAuditLogs",
                column: "OccurredAt");

            // Phase 8A: the platform audit log is append-only, even for the application's own login.
            // Wrapped in EXEC because CREATE TRIGGER must start its own batch (the idempotent script wraps steps in IF blocks).
            migrationBuilder.Sql(@"
EXEC(N'CREATE TRIGGER dbo.TR_PlatformAuditLogs_AppendOnly
ON dbo.PlatformAuditLogs
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51080, ''PlatformAuditLogs is append-only; UPDATE and DELETE are not permitted.'', 1;
END;');");

            // Phase 8A: seed the four proposal roles. Insert-only and idempotent; existing rows untouched.
            // Fixed IDs match Printcconnect.api/Security/AppRoles.cs.
            migrationBuilder.Sql(@"
INSERT INTO dbo.AspNetRoles (Id, Name, NormalizedName, ConcurrencyStamp)
SELECT v.Id, v.Name, UPPER(v.Name), CONVERT(nvarchar(36), NEWID())
FROM (VALUES
    (N'8a000000-0000-0000-0000-000000000001', N'SuperAdmin'),
    (N'8a000000-0000-0000-0000-000000000002', N'Admin'),
    (N'8a000000-0000-0000-0000-000000000003', N'Manager'),
    (N'8a000000-0000-0000-0000-000000000004', N'Staff')
) AS v(Id, Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AspNetRoles r WHERE r.NormalizedName = UPPER(v.Name));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removes only the Phase 8A seeded roles (and, by Identity's cascade, their user-role links).
            // AspNetRoles was empty before Phase 8A, so this restores the previous state. No user rows are touched.
            migrationBuilder.Sql(@"
DELETE FROM dbo.AspNetRoles WHERE Id IN (
    N'8a000000-0000-0000-0000-000000000001', N'8a000000-0000-0000-0000-000000000002',
    N'8a000000-0000-0000-0000-000000000003', N'8a000000-0000-0000-0000-000000000004');");

            // Dropping PlatformAuditLogs also drops its trigger. Export the table first if its history matters (see plan section 8).
            migrationBuilder.DropTable(
                name: "CompanyUsers");

            migrationBuilder.DropTable(
                name: "PlatformAuditLogs");
        }
    }
}
