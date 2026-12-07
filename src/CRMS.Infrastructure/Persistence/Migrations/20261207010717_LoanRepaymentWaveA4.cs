using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LoanRepaymentWaveA4 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SubjectKey",
                table: "ServicingReconciliationExceptions",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ServicingReconciliationExceptions_FacilityId_ExceptionType_~1",
                table: "ServicingReconciliationExceptions",
                columns: new[] { "FacilityId", "ExceptionType", "SubjectKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ServicingReconciliationExceptions_FacilityId_ExceptionType_~1",
                table: "ServicingReconciliationExceptions");

            migrationBuilder.DropColumn(
                name: "SubjectKey",
                table: "ServicingReconciliationExceptions");
        }
    }
}
