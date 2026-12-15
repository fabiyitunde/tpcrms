using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfFinancingPortalDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LineId",
                table: "RhshfFinancingLines",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "ProviderAssignmentStatus",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ProviderRateId",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ProviderRegistrationReference",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ProviderStatus",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ServiceInputReference",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "SupplierCatalogueReference",
                table: "RhshfFinancingLines",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "PortalDistinctFinancedFarmerCount",
                table: "RhshfCreditProfiles",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PortalFinancedFarmerCount",
                table: "RhshfCreditProfiles",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortalFinancedFarmerCountBasis",
                table: "RhshfCreditProfiles",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LineId",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "ProviderAssignmentStatus",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "ProviderRateId",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "ProviderRegistrationReference",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "ProviderStatus",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "ServiceInputReference",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "SupplierCatalogueReference",
                table: "RhshfFinancingLines");

            migrationBuilder.DropColumn(
                name: "PortalDistinctFinancedFarmerCount",
                table: "RhshfCreditProfiles");

            migrationBuilder.DropColumn(
                name: "PortalFinancedFarmerCount",
                table: "RhshfCreditProfiles");

            migrationBuilder.DropColumn(
                name: "PortalFinancedFarmerCountBasis",
                table: "RhshfCreditProfiles");
        }
    }
}
