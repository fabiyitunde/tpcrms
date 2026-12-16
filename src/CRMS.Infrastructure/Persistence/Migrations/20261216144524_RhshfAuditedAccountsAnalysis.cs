using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfAuditedAccountsAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AuditorFrcNumber",
                table: "RhshfFinancialStatements",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "AuditorSignatureSeen",
                table: "RhshfFinancialStatements",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "BankBorrowings",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DirectorsLoans",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DirectorsLoansSubordinated",
                table: "RhshfFinancialStatements",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityPerAccounts",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LeaseLiabilities",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ProfitAfterTax",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ProfitBeforeTax",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceDocumentId",
                table: "RhshfFinancialStatements",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<decimal>(
                name: "TotalCurrentAssets",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalCurrentLiabilities",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalNonCurrentAssets",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalNonCurrentLiabilities",
                table: "RhshfFinancialStatements",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MaxGearing",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinCurrentRatio",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinNetMarginPercent",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinQuickRatio",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AuditorFrcNumber",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "AuditorSignatureSeen",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "BankBorrowings",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "DirectorsLoans",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "DirectorsLoansSubordinated",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "EquityPerAccounts",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "LeaseLiabilities",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "ProfitAfterTax",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "ProfitBeforeTax",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "SourceDocumentId",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "TotalCurrentAssets",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "TotalCurrentLiabilities",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "TotalNonCurrentAssets",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "TotalNonCurrentLiabilities",
                table: "RhshfFinancialStatements");

            migrationBuilder.DropColumn(
                name: "MaxGearing",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MinCurrentRatio",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MinNetMarginPercent",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MinQuickRatio",
                table: "RhshfAppraisalThresholds");
        }
    }
}
