using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCacCompanyProfileToLoanApplication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CacAddress",
                table: "LoanApplications",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "CacCity",
                table: "LoanApplications",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<long>(
                name: "CacCompanyId",
                table: "LoanApplications",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CacEntityType",
                table: "LoanApplications",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "CacFetchedAt",
                table: "LoanApplications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CacNatureOfBusiness",
                table: "LoanApplications",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "CacRawJson",
                table: "LoanApplications",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "CacRegistrationDate",
                table: "LoanApplications",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "CacShareCapital",
                table: "LoanApplications",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CacState",
                table: "LoanApplications",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "CacStatus",
                table: "LoanApplications",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CacAddress",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacCity",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacCompanyId",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacEntityType",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacFetchedAt",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacNatureOfBusiness",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacRawJson",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacRegistrationDate",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacShareCapital",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacState",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CacStatus",
                table: "LoanApplications");
        }
    }
}
