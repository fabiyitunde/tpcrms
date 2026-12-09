using System.Text.RegularExpressions;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CRMS.Infrastructure.Tests.Integration;

/// <summary>
/// CRMS-LR-018 §16 (L18-DB, DOD-03, DOD-10): the database keeps one authority for each financial identity, and no repayment-module
/// migration drops or renames a table the CRMS's credit and financial records live in. Read from the EF model the CRMS runs on and
/// from the migration sources, so a later change that loosens either fails here.
/// </summary>
public class Lr018DatabaseCompatibilityTests
{
    private static IModel Model() => FacilityTestCases.NewDb(nameof(Lr018DatabaseCompatibilityTests)).Model;

    private static bool HasUnique(IModel model, string table, params string[] columns) =>
        model.GetEntityTypes().Where(e => e.GetTableName() == table)
            .SelectMany(e => e.GetIndexes())
            .Any(i => i.IsUnique && i.Properties.Select(p => p.GetColumnName()).SequenceEqual(columns));

    [Theory]
    // One facility per loan, per case and cycle, per reference (no second facility register, §7).
    [InlineData("CreditFacilities", new[] { "FacilityReference" })]
    [InlineData("CreditFacilities", new[] { "Track", "SourceId", "Cycle" })]
    [InlineData("CreditFacilities", new[] { "CbsLoanId" })]
    // One borrower per participant and per core banking client in each source system (INT-006).
    [InlineData("BorrowerPartyLinks", new[] { "SourceSystem", "ExternalPartyId" })]
    [InlineData("BorrowerPartyLinks", new[] { "SourceSystem", "CbsClientId" })]
    public void L18_DB_and_DOD_03_each_financial_identity_has_one_authority_held_by_a_unique_index(string table, string[] columns) =>
        Assert.True(HasUnique(Model(), table, columns), $"{table} needs a unique index on ({string.Join(", ", columns)}).");

    [Fact]
    public void L18_DB_one_table_each_for_facilities_the_mirror_the_projection_schedules_and_postings()
    {
        // No programme keeps its own ledger: each of these is one table across RH-SHF, NAMP, corporate and later programmes.
        var tables = Model().GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct().ToList();
        string[] ledgerWords = ["FinancialEvent", "BalanceProjection", "ScheduleVersion", "PostingInstruction", "Ledger", "Subledger"];
        string[] programmeWords = ["Rhshf", "Namp", "Cpf", "Napeifp", "Gmp", "Corporate"];
        Assert.DoesNotContain(tables, t => ledgerWords.Any(t.Contains) && programmeWords.Any(t.Contains));
        Assert.Single(tables, t => t == "CreditFacilities");
        Assert.Single(tables, t => t == "LoanFinancialEvents");
        Assert.Single(tables, t => t == "LoanBalanceProjections");
        Assert.Single(tables, t => t == "BorrowerPartyLinks");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CRMS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository root (CRMS.slnx).");
    }

    /// <summary>The tables the credit and financial records live in (§16: never dropped or renamed without an approved plan).</summary>
    private static readonly string[] FinancialTables =
    [
        "LoanApplications", "NampApplications", "RhshfCreditProfiles", "RhshfOffers", "RhshfDisbursements", "OfferLetters",
        "CreditFacilities", "FacilityBookingAttempts", "FacilityDrawdowns", "LoanFinancialEvents", "LoanBalanceProjections",
        "ScheduleVersions", "FinancialPostingInstructions", "ServicingReconciliationExceptions", "RhshfCallbackAttempts",
        "ApprovalRequests", "RepaymentReservations", "GrainAllocations", "BorrowerPartyLinks", "FinancialSwitches", "FinancialSwitchChanges",
    ];

    [Fact]
    public void L18_DB_no_migration_drops_or_renames_a_financial_table_and_no_repayment_migration_drops_a_column_of_one()
    {
        var folder = Path.Combine(RepoRoot(), "src", "CRMS.Infrastructure", "Persistence", "Migrations");
        var problems = new List<string>();
        foreach (var file in Directory.GetFiles(folder, "*.cs").Where(f => !f.EndsWith(".Designer.cs") && !f.EndsWith("ModelSnapshot.cs")))
        {
            var text = File.ReadAllText(file);
            var up = Regex.Match(text, @"void Up\(MigrationBuilder migrationBuilder\)(?<body>.*?)void Down\(", RegexOptions.Singleline).Groups["body"].Value;
            foreach (var table in FinancialTables)
            {
                if (Regex.IsMatch(up, $@"(DropTable|RenameTable)\(\s*name:\s*""{table}""")) problems.Add($"{Path.GetFileName(file)} drops or renames {table}");
                // The repayment module's own migrations must be additive on these tables (CLAUDE.md: DropColumn is not caught by CI).
                if (Path.GetFileName(file).Contains("LoanRepayment")
                    && Regex.IsMatch(up, $@"DropColumn\(\s*name:\s*""\w+"",\s*table:\s*""{table}"""))
                    problems.Add($"{Path.GetFileName(file)} drops a column of {table}");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
