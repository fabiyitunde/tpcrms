using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfCollateralValuation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AcceptedPercentOfForcedSale",
                table: "RhshfCollaterals",
                type: "decimal(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ForcedSaleValue",
                table: "RhshfCollaterals",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OpenMarketValue",
                table: "RhshfCollaterals",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegisteredOwnerName",
                table: "RhshfCollaterals",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RegisteredOwnerRelationship",
                table: "RhshfCollaterals",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ValuationDate",
                table: "RhshfCollaterals",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValuationRecordedAt",
                table: "RhshfCollaterals",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ValuationRecordedByUserId",
                table: "RhshfCollaterals",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "ValuerName",
                table: "RhshfCollaterals",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcceptedPercentOfForcedSale",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "ForcedSaleValue",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "OpenMarketValue",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "RegisteredOwnerName",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "RegisteredOwnerRelationship",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "ValuationDate",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "ValuationRecordedAt",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "ValuationRecordedByUserId",
                table: "RhshfCollaterals");

            migrationBuilder.DropColumn(
                name: "ValuerName",
                table: "RhshfCollaterals");
        }
    }
}
