using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RhshfRecommendedLoanAmount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RecommendedForCycle",
                table: "RhshfCreditProfiles",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RecommendedLoanAmount",
                table: "RhshfCreditProfiles",
                type: "decimal(18,2)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecommendedForCycle",
                table: "RhshfCreditProfiles");

            migrationBuilder.DropColumn(
                name: "RecommendedLoanAmount",
                table: "RhshfCreditProfiles");
        }
    }
}
