using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SmartComplyConsolidatedCredit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "FactorCode",
                table: "BureauScoreFactors",
                type: "varchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(20)",
                oldMaxLength: 20)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AlterColumn<string>(
                name: "ScoreGrade",
                table: "BureauReports",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(10)",
                oldMaxLength: 10,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "BureauSearchedAt",
                table: "BureauReports",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CalledFromHost",
                table: "BureauReports",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "DurationMs",
                table: "BureauReports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "BureauReports",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "HasCreditHistory",
                table: "BureauReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HttpStatus",
                table: "BureauReports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Product",
                table: "BureauReports",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReportStatus",
                table: "BureauReports",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RequestId",
                table: "BureauReports",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "RetrievedAt",
                table: "BureauReports",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmartComplyReportId",
                table: "BureauReports",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Warnings",
                table: "BureauReports",
                type: "varchar(2000)",
                maxLength: 2000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Bureau",
                table: "BureauAccounts",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "BureauReportSectionId",
                table: "BureauAccounts",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "DaysOverdue",
                table: "BureauAccounts",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BureauReportSections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    BureauReportId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Bureau = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BureauName = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Detail = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RetrievedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    HasCreditHistory = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    LastReported = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    TotalLoans = table.Column<int>(type: "int", nullable: true),
                    Institutions = table.Column<int>(type: "int", nullable: true),
                    ActiveLoans = table.Column<int>(type: "int", nullable: true),
                    ClosedLoans = table.Column<int>(type: "int", nullable: true),
                    PerformingLoans = table.Column<int>(type: "int", nullable: true),
                    DelinquentFacilities = table.Column<int>(type: "int", nullable: true),
                    OverdueAccounts = table.Column<int>(type: "int", nullable: true),
                    Borrowed = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Outstanding = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Overdue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    HighestLoan = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    MonthlyInstalment = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MaxDaysOverdue = table.Column<int>(type: "int", nullable: true),
                    Judgements = table.Column<int>(type: "int", nullable: true),
                    JudgementAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    LastJudgementDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DishonouredCheques = table.Column<int>(type: "int", nullable: true),
                    DishonouredAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    LastDishonouredDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Rating = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EnquiriesLast3Months = table.Column<int>(type: "int", nullable: true),
                    EnquiriesLast12Months = table.Column<int>(type: "int", nullable: true),
                    EnquiriesLast36Months = table.Column<int>(type: "int", nullable: true),
                    LoanRows = table.Column<int>(type: "int", nullable: false),
                    ScoreValue = table.Column<int>(type: "int", nullable: true),
                    ScoreModel = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ScoreRating = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ScoreDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ScoreReasons = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HighestDelinquencyRating = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DirectorCount = table.Column<int>(type: "int", nullable: false),
                    RawJson = table.Column<string>(type: "LONGTEXT", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BureauReportSections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BureauReportSections_BureauReports_BureauReportId",
                        column: x => x.BureauReportId,
                        principalTable: "BureauReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_BureauReports_SmartComplyReportId",
                table: "BureauReports",
                column: "SmartComplyReportId");

            migrationBuilder.CreateIndex(
                name: "IX_BureauAccounts_BureauReportSectionId",
                table: "BureauAccounts",
                column: "BureauReportSectionId");

            migrationBuilder.CreateIndex(
                name: "IX_BureauReportSections_BureauReportId",
                table: "BureauReportSections",
                column: "BureauReportId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BureauReportSections");

            migrationBuilder.DropIndex(
                name: "IX_BureauReports_SmartComplyReportId",
                table: "BureauReports");

            migrationBuilder.DropIndex(
                name: "IX_BureauAccounts_BureauReportSectionId",
                table: "BureauAccounts");

            migrationBuilder.DropColumn(
                name: "BureauSearchedAt",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "CalledFromHost",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "DurationMs",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "HasCreditHistory",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "HttpStatus",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "Product",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "ReportStatus",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "RequestId",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "RetrievedAt",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "SmartComplyReportId",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "Warnings",
                table: "BureauReports");

            migrationBuilder.DropColumn(
                name: "Bureau",
                table: "BureauAccounts");

            migrationBuilder.DropColumn(
                name: "BureauReportSectionId",
                table: "BureauAccounts");

            migrationBuilder.DropColumn(
                name: "DaysOverdue",
                table: "BureauAccounts");

            migrationBuilder.AlterColumn<string>(
                name: "FactorCode",
                table: "BureauScoreFactors",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(50)",
                oldMaxLength: 50)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AlterColumn<string>(
                name: "ScoreGrade",
                table: "BureauReports",
                type: "varchar(10)",
                maxLength: 10,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(50)",
                oldMaxLength: 50,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");
        }
    }
}
