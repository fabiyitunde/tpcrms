using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRMS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Loan repayment wave A, part 1 (CRMSQA#7, #9, #24). Additive only.
    /// <para>
    /// After a half-applied attempt: MySQL cannot roll back DDL, so if this migration ever stops
    /// partway, the columns and tables it reached stay, and a second run fails on the first of them
    /// ("Duplicate column name" or "Table ... already exists"). The one step that could fail on the
    /// data, the unique index on booked RH-SHF rows, is conditional, so stopping partway now needs an
    /// infrastructure fault (lost connection, missing privilege). Recovery is by hand and never by
    /// deleting data: see which steps ran (docs/loan-repayment/test-environment-checks.md, check A),
    /// run the remaining steps from this file, then insert its __EFMigrationsHistory row. The same
    /// applies to LoanRepaymentWaveA2, whose steps are all new tables, one new column and indexes on
    /// those new tables.
    /// </para>
    /// </summary>
    public partial class LoanRepaymentWaveA1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "CoreBankingDisbursedOn",
                table: "RhshfDisbursements",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KfsStoragePath",
                table: "OfferLetters",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ScheduleStoragePath",
                table: "OfferLetters",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "CoreBankingBookingClaimedAt",
                table: "LoanApplications",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CoreBankingBookingClaimedByUserId",
                table: "LoanApplications",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "BookedCycleNumber",
                table: "RhshfDisbursements",
                type: "int",
                nullable: true,
                computedColumnSql: "CASE WHEN `Status` = 'Booked' THEN `CycleNumber` END",
                stored: true);

            migrationBuilder.CreateTable(
                name: "CreditFacilities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FacilityReference = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Track = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Cycle = table.Column<int>(type: "int", nullable: false),
                    SourceReference = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BorrowerPartyName = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BorrowerPartyId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BorrowerType = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Programme = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Season = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OfferId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    OfferVersion = table.Column<int>(type: "int", nullable: true),
                    ProductId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    CbsProductId = table.Column<int>(type: "int", nullable: true),
                    ProductCode = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ApprovedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    FacilityLimit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BookedPrincipal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    DrawnPrincipal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    CbsLoanId = table.Column<long>(type: "bigint", nullable: true),
                    CbsLoanAccountNumber = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CbsClientId = table.Column<long>(type: "bigint", nullable: true),
                    RepaymentAccountNumberMasked = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RepaymentAccountRef = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BookingDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DisbursementDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditFacilities", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "FinancialSwitches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsOn = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Environment = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProgrammeScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProductScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ApprovalReference = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivationProcedure = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActivatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ActivatedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ActivatedByName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeactivatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeactivatedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    DeactivatedByName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingIsOn = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    PendingEnvironment = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingProgrammeScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingProductScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingApprovalReference = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingReason = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingRequestedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    PendingRequestedByName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PendingRequestedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialSwitches", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ServicingPolicyVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Key = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ValueJson = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<int>(type: "int", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reason = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MakerUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    MakerName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SubmittedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CheckerUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    CheckerName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DecidedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RejectionReason = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SupersededAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SupersededByVersion = table.Column<int>(type: "int", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServicingPolicyVersions", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "FacilityBookingAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreditFacilityId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AttemptNumber = table.Column<int>(type: "int", nullable: false),
                    AttemptedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    AttemptedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    AttemptedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Outcome = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CbsLoanId = table.Column<long>(type: "bigint", nullable: true),
                    CbsLoanAccountNumber = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Resumed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ErrorText = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExposureMatchStatus = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExposureOtherBorrowerFacilities = table.Column<int>(type: "int", nullable: true),
                    ExposureOtherRelationships = table.Column<int>(type: "int", nullable: true),
                    ExposureActiveDirectOutstanding = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    ExposureActiveContingent = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    ExposureError = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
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
                    table.PrimaryKey("PK_FacilityBookingAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FacilityBookingAttempts_CreditFacilities_CreditFacilityId",
                        column: x => x.CreditFacilityId,
                        principalTable: "CreditFacilities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "FinancialSwitchChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FinancialSwitchId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SwitchName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Action = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsOnBefore = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    IsOnAfter = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Environment = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProgrammeScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProductScope = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ApprovalReference = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reason = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    ActorName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    OccurredAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ModifiedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialSwitchChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FinancialSwitchChanges_FinancialSwitches_FinancialSwitchId",
                        column: x => x.FinancialSwitchId,
                        principalTable: "FinancialSwitches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CreditFacilities_CbsLoanId",
                table: "CreditFacilities",
                column: "CbsLoanId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditFacilities_FacilityReference",
                table: "CreditFacilities",
                column: "FacilityReference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditFacilities_Status",
                table: "CreditFacilities",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_CreditFacilities_Track_SourceId_Cycle",
                table: "CreditFacilities",
                columns: new[] { "Track", "SourceId", "Cycle" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FacilityBookingAttempts_CreditFacilityId_AttemptNumber",
                table: "FacilityBookingAttempts",
                columns: new[] { "CreditFacilityId", "AttemptNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialSwitchChanges_FinancialSwitchId_OccurredAt",
                table: "FinancialSwitchChanges",
                columns: new[] { "FinancialSwitchId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialSwitches_Name",
                table: "FinancialSwitches",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServicingPolicyVersions_Key_Status",
                table: "ServicingPolicyVersions",
                columns: new[] { "Key", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ServicingPolicyVersions_Key_Version",
                table: "ServicingPolicyVersions",
                columns: new[] { "Key", "Version" },
                unique: true);

            // One booked loan per RH-SHF case per cycle (CRMSQA#7). An environment may already hold two
            // Booked rows for one case and cycle, left by the very race this index closes; a plain
            // CREATE UNIQUE INDEX would then fail the deploy halfway. Migrations never change or remove
            // data, so the index is created only when no such pair exists (and it is not there already).
            // Otherwise the migration completes without it, startup logs the cases, and Financial
            // Controls shows them until they are resolved and the index is created by hand
            // (docs/loan-repayment/test-environment-checks.md). The model, the Designer and the snapshot
            // still declare the index: they describe the intended schema.
            migrationBuilder.Sql(CreateBookedCycleIndexIfSafeSql, suppressTransaction: true);
        }

        /// <summary>
        /// MySQL 8. Counts the (case, cycle) pairs holding more than one Booked row and whether the index
        /// already exists, then runs either the CREATE UNIQUE INDEX or a no-op through a prepared
        /// statement, since MySQL has no conditional DDL outside a stored routine.
        /// </summary>
        internal const string CreateBookedCycleIndexIfSafeSql = @"
SET @crms_booked_dup_pairs := (
    SELECT COUNT(*) FROM (
        SELECT `RhshfCreditProfileId`, `CycleNumber`
        FROM `RhshfDisbursements`
        WHERE `Status` = 'Booked'
        GROUP BY `RhshfCreditProfileId`, `CycleNumber`
        HAVING COUNT(*) > 1
    ) AS `crms_dups`);
SET @crms_booked_index_exists := (
    SELECT COUNT(*) FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'RhshfDisbursements'
      AND INDEX_NAME = 'IX_RhshfDisbursements_Profile_BookedCycle');
SET @crms_booked_index_sql := IF(@crms_booked_dup_pairs = 0 AND @crms_booked_index_exists = 0,
    'CREATE UNIQUE INDEX `IX_RhshfDisbursements_Profile_BookedCycle` ON `RhshfDisbursements` (`RhshfCreditProfileId`, `BookedCycleNumber`)',
    'SELECT 1');
PREPARE crms_booked_index_stmt FROM @crms_booked_index_sql;
EXECUTE crms_booked_index_stmt;
DEALLOCATE PREPARE crms_booked_index_stmt;";

        /// <summary>The reverse: drops the index only when it is there.</summary>
        internal const string DropBookedCycleIndexIfPresentSql = @"
SET @crms_booked_index_exists := (
    SELECT COUNT(*) FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'RhshfDisbursements'
      AND INDEX_NAME = 'IX_RhshfDisbursements_Profile_BookedCycle');
SET @crms_booked_index_sql := IF(@crms_booked_index_exists > 0,
    'DROP INDEX `IX_RhshfDisbursements_Profile_BookedCycle` ON `RhshfDisbursements`',
    'SELECT 1');
PREPARE crms_booked_index_stmt FROM @crms_booked_index_sql;
EXECUTE crms_booked_index_stmt;
DEALLOCATE PREPARE crms_booked_index_stmt;";

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FacilityBookingAttempts");

            migrationBuilder.DropTable(
                name: "FinancialSwitchChanges");

            migrationBuilder.DropTable(
                name: "ServicingPolicyVersions");

            migrationBuilder.DropTable(
                name: "CreditFacilities");

            migrationBuilder.DropTable(
                name: "FinancialSwitches");

            migrationBuilder.Sql(DropBookedCycleIndexIfPresentSql, suppressTransaction: true);

            migrationBuilder.DropColumn(
                name: "BookedCycleNumber",
                table: "RhshfDisbursements");

            migrationBuilder.DropColumn(
                name: "CoreBankingDisbursedOn",
                table: "RhshfDisbursements");

            migrationBuilder.DropColumn(
                name: "KfsStoragePath",
                table: "OfferLetters");

            migrationBuilder.DropColumn(
                name: "ScheduleStoragePath",
                table: "OfferLetters");

            migrationBuilder.DropColumn(
                name: "CoreBankingBookingClaimedAt",
                table: "LoanApplications");

            migrationBuilder.DropColumn(
                name: "CoreBankingBookingClaimedByUserId",
                table: "LoanApplications");
        }
    }
}
