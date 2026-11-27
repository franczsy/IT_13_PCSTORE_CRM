using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrintConnect.infrastructure.Data;

#nullable disable
namespace PrintConnect.infrastructure.Migrations.TenantCrmDb;

[DbContext(typeof(TenantCrmDbContext))]
[Migration("20261122110000_SeparateComplaints")]
public sealed class SeparateComplaints : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Complaints",
            columns: table => new
            {
                ComplaintId = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                LegacyInquiryId = table.Column<int>(type: "int", nullable: true),
                CustomerName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                EmailAddress = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Message = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Complaints", x => x.ComplaintId));

        migrationBuilder.CreateIndex(
            name: "IX_Complaints_LegacyInquiryId",
            table: "Complaints",
            column: "LegacyInquiryId",
            unique: true,
            filter: "[LegacyInquiryId] IS NOT NULL");

        // A single EF migration transaction moves existing complaints, checks counts,
        // and removes them from Inquiries. Failure rolls back the entire operation.
        migrationBuilder.Sql(@"
            INSERT INTO dbo.Complaints
                (LegacyInquiryId, CustomerName, EmailAddress, Subject, Message, Status, CreatedAt)
            SELECT InquiryId, CustomerName, EmailAddress, Subject, Message, Status, CreatedAt
            FROM dbo.Inquiries WHERE UPPER(LTRIM(RTRIM([Type]))) = 'COMPLAINT';

            IF (SELECT COUNT(*) FROM dbo.Inquiries WHERE UPPER(LTRIM(RTRIM([Type]))) = 'COMPLAINT')
               <> (SELECT COUNT(*) FROM dbo.Complaints WHERE LegacyInquiryId IS NOT NULL)
                THROW 51000, 'Complaint migration count mismatch; nothing should be deleted.', 1;

            DELETE FROM dbo.Inquiries WHERE UPPER(LTRIM(RTRIM([Type]))) = 'COMPLAINT';
        ");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
            SET IDENTITY_INSERT dbo.Inquiries ON;
            INSERT INTO dbo.Inquiries (InquiryId, CustomerName, EmailAddress, Subject, Message, [Type], Status, CreatedAt)
            SELECT LegacyInquiryId, CustomerName, EmailAddress, Subject, Message, 'Complaint', Status, CreatedAt
            FROM dbo.Complaints WHERE LegacyInquiryId IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.Inquiries i WHERE i.InquiryId = dbo.Complaints.LegacyInquiryId);
            SET IDENTITY_INSERT dbo.Inquiries OFF;
        ");
        migrationBuilder.DropTable("Complaints");
    }
}
