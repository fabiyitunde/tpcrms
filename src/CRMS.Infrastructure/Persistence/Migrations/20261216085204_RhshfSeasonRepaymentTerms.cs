using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfSeasonRepaymentTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GraceMonths",
                table: "RhshfOffers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Season",
                table: "RhshfOffers",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "GraceMonths",
                table: "RhshfFinancialAppraisalReports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Season",
                table: "RhshfCreditProfiles",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unknown")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "SeasonSetManually",
                table: "RhshfCreditProfiles",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "RhshfDryGraceMonths",
                table: "LoanProducts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RhshfDryTenorMonths",
                table: "LoanProducts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RhshfWetGraceMonths",
                table: "LoanProducts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RhshfWetTenorMonths",
                table: "LoanProducts",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GraceMonths",
                table: "RhshfOffers");

            migrationBuilder.DropColumn(
                name: "Season",
                table: "RhshfOffers");

            migrationBuilder.DropColumn(
                name: "GraceMonths",
                table: "RhshfFinancialAppraisalReports");

            migrationBuilder.DropColumn(
                name: "Season",
                table: "RhshfCreditProfiles");

            migrationBuilder.DropColumn(
                name: "SeasonSetManually",
                table: "RhshfCreditProfiles");

            migrationBuilder.DropColumn(
                name: "RhshfDryGraceMonths",
                table: "LoanProducts");

            migrationBuilder.DropColumn(
                name: "RhshfDryTenorMonths",
                table: "LoanProducts");

            migrationBuilder.DropColumn(
                name: "RhshfWetGraceMonths",
                table: "LoanProducts");

            migrationBuilder.DropColumn(
                name: "RhshfWetTenorMonths",
                table: "LoanProducts");
        }
    }
}
