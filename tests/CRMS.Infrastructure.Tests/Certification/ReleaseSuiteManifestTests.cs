using System.Text.Json;
using System.Text.RegularExpressions;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// The 13 release test suites (CRMS-LR-020 §15, TS-01 to TS-13) are real groupings: docs/loan-repayment/certification/test-suites.json
/// maps each to test classes that exist, the runner script reads that file, and nothing in it points at a class that was
/// renamed or removed.
/// </summary>
public partial class ReleaseSuiteManifestTests
{
    private static readonly string[] SuiteNames =
    [
        "FinancialCalculationGoldenMaster", "FacilityBookingIntegration", "RepaymentAllocation", "GrainSettlementExclusivity",
        "CashRepaymentReconciliation", "MixedRepaymentConcurrency", "MakerCheckerSecurity", "CoreBankingPostingContract",
        "GeneralLedgerReconciliation", "FinancialReversal", "HistoricalOpeningBalance", "CrossProgrammeIntegration", "FinancialActivationGate",
    ];

    private sealed record Suite(string Id, string Name, string Gate, string Proves, string[] Classes, string[] RealDb, string[] Live);
    private sealed record Manifest(Suite[] Suites);

    /// <summary>The repository root: the folder holding CRMS.slnx.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CRMS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("CRMS.slnx not found above the test folder.");
    }

    private static Manifest Load() =>
        JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(RepoRoot(), "docs", "loan-repayment", "certification", "test-suites.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [GeneratedRegex(@"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex ClassDeclaration();

    private static HashSet<string> TestClasses() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => ClassDeclaration().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void TS_01_to_TS_13_are_the_issues_thirteen_suites_in_order()
    {
        var m = Load();
        Assert.Equal(SuiteNames, m.Suites.Select(s => s.Name));
        Assert.Equal(Enumerable.Range(1, 13).Select(i => $"TS-{i:00}"), m.Suites.Select(s => s.Id));
        Assert.All(m.Suites, s => Assert.Matches("^G[1-8]$", s.Gate));
    }

    [Fact]
    public void TS_every_suite_maps_to_test_classes_that_exist_and_runs_something_without_Docker_or_the_sandbox()
    {
        var known = TestClasses();
        foreach (var s in Load().Suites)
        {
            Assert.NotEmpty(s.Classes);
            foreach (var c in s.Classes.Concat(s.RealDb).Concat(s.Live))
                Assert.True(known.Contains(c), $"{s.Id} {s.Name} names {c}, which is not a test class.");
            Assert.All(s.Classes, c => Assert.DoesNotContain("RealDb", c));
            Assert.All(s.Classes, c => Assert.DoesNotContain("LiveIntegration", c));
            Assert.All(s.RealDb, c => Assert.Contains("RealDb", c));
            Assert.All(s.Live, c => Assert.Contains("LiveIntegration", c));
            Assert.Equal(s.Classes.Length, s.Classes.Distinct().Count());
        }
    }

    [Fact]
    public void TS_every_real_database_suite_in_the_test_project_belongs_to_a_release_suite()
    {
        var mapped = Load().Suites.SelectMany(s => s.RealDb).ToHashSet();
        var realDb = TestClasses().Where(c => c.EndsWith("RealDbTests", StringComparison.Ordinal)).ToList();
        Assert.All(realDb, c => Assert.Contains(c, mapped));
    }

    [Fact]
    public void TS_the_runner_script_reads_the_manifest_and_writes_a_result_per_suite()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "run-release-suites.ps1"));
        Assert.Contains("test-suites.json", script);
        Assert.Contains("LiveIntegration", script);
        Assert.Contains("evidence.zip", script);
        Assert.Contains("summary.md", script);
    }
}
