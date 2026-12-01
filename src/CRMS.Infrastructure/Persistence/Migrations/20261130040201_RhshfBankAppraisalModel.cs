using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfBankAppraisalModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AggregationLossPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BankCharges",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BankChargesPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Bcr",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BcrPass",
                table: "RhshfFinancialAppraisalReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BorrowerEquity",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DirectProjectCost",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EquityPass",
                table: "RhshfFinancialAppraisalReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EquityPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FieldCosts",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FieldOpCostPerHectare",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "GrossOutputKg",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,3)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LoanToTurnoverPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(12,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ManagementOverheads",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ModelVersion",
                table: "RhshfFinancialAppraisalReports",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<decimal>(
                name: "NetMarketableKg",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,3)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NpvPass",
                table: "RhshfFinancialAppraisalReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ObligorPass",
                table: "RhshfFinancialAppraisalReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PeakTurnover",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PeakTurnoverYear",
                table: "RhshfFinancialAppraisalReports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RevenueCoverage",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuggestedVerdict",
                table: "RhshfFinancialAppraisalReports",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "ThresholdMaxLoanToPeakTurnoverPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(12,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ThresholdMinBcr",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ThresholdMinBorrowerEquityPercent",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(10,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ThresholdObligorLimit",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TurnoverCapPass",
                table: "RhshfFinancialAppraisalReports",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UpfrontFees",
                table: "RhshfFinancialAppraisalReports",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BankChargesPercent",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "MaxLoanToPeakTurnoverPercent",
                table: "RhshfAppraisalThresholds",
                type: "decimal(12,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "MinBcr",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "MinBorrowerEquityPercent",
                table: "RhshfAppraisalThresholds",
                type: "decimal(10,4)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ObligorLimit",
                table: "RhshfAppraisalThresholds",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AggregationLossPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "BankCharges",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "BankChargesPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "Bcr",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "BcrPass",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "BorrowerEquity",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "DirectProjectCost",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "EquityPass",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "EquityPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "FieldCosts",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "FieldOpCostPerHectare",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "GrossOutputKg",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "LoanToTurnoverPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ManagementOverheads",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ModelVersion",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "NetMarketableKg",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "NpvPass",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ObligorPass",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "PeakTurnover",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "PeakTurnoverYear",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "RevenueCoverage",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "SuggestedVerdict",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ThresholdMaxLoanToPeakTurnoverPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ThresholdMinBcr",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ThresholdMinBorrowerEquityPercent",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "ThresholdObligorLimit",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "TurnoverCapPass",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "UpfrontFees",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "BankChargesPercent",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MaxLoanToPeakTurnoverPercent",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MinBcr",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "MinBorrowerEquityPercent",
                table: "RhshfAppraisalThresholds");

            migrationBuilder.DropColumn(
                name: "ObligorLimit",
                table: "RhshfAppraisalThresholds");
        }
    }
}
