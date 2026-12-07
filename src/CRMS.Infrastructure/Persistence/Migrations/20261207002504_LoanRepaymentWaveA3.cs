using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LoanRepaymentWaveA3 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ResolutionRequestedAt",
                table: "ServicingReconciliationExceptions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionRequestedBy",
                table: "ServicingReconciliationExceptions",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "ResolutionRequestedByUserId",
                table: "ServicingReconciliationExceptions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "ResolvedByUserId",
                table: "ServicingReconciliationExceptions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "ServicingReconciliationExceptions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DebitHistoryReadThrough",
                table: "CreditFacilities",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DisbursementDateFromCoreBanking",
                table: "CreditFacilities",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServicingExceptionResolutionSteps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ExceptionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Action = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ActorName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Expected = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Actual = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    OccurredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServicingExceptionResolutionSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServicingExceptionResolutionSteps_ServicingReconciliationExc~",
                        column: x => x.ExceptionId,
                        principalTable: "ServicingReconciliationExceptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ServicingExceptionResolutionSteps_ExceptionId_OccurredAt",
                table: "ServicingExceptionResolutionSteps",
                columns: new[] { "ExceptionId", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServicingExceptionResolutionSteps");

            migrationBuilder.DropColumn(
                name: "ResolutionRequestedAt",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "ResolutionRequestedBy",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "ResolutionRequestedByUserId",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "ResolvedByUserId",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "DebitHistoryReadThrough",
                table: "CreditFacilities");

            migrationBuilder.DropColumn(
                name: "DisbursementDateFromCoreBanking",
                table: "CreditFacilities");
        }
    }
}
