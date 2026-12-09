using System.IO.Compression;
using System.Text;
using CRMS.Application.Certification;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// The release evidence register (CRMS-LR-020 §13, EVREG): each requirement to the test run that proves it to the stored,
/// fingerprinted artefact, with a second person's review; a run imported twice is one run; a tampered artefact is found.
/// </summary>
public class ReleaseEvidenceTests
{
    private const string Register = """
        ## LR-013 (#17): core banking / GL posting and confirmation

        | ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
        |---|---|---|---|---|---|---|---|
        | CBS-001 | A posting is confirmed | CRMS | B | `PostingOrchestrator` | PostingOrchestratorTests.CBS_001_and_CBS_R001_a_valid_posting, Second_method_of_the_same_class | abc | Pass (test) |
        | CBS-006 | Same source once | CRMS | B | `PostingOrchestrator` | PostingOrchestratorTests.CBS_006_* | abc | Pass (test) |

        ## LR-020 (#24): release certification and controlled activation

        | ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
        |---|---|---|---|---|---|---|---|
        | UAT-033 | Switch off: no activation | CRMS | E | `Certification` | UAT | — | Not started |

        ## Defaults used for open BOA decisions

        | Issue | Code | Question | Default used | Configurable |
        |---|---|---|---|---|
        | LR-020 | T1 | Who owns the workbook | CRMS | n/a |
        """;

    private static string Trx(params (string Name, string Outcome, string? Message)[] results)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><Results>");
        foreach (var (name, outcome, message) in results)
        {
            sb.Append($"<UnitTestResult testName=\"{name}\" outcome=\"{outcome}\">");
            if (message is not null) sb.Append($"<Output><ErrorInfo><Message>{message}</Message></ErrorInfo></Output>");
            sb.Append("</UnitTestResult>");
        }
        var passed = results.Count(r => r.Outcome == "Passed");
        var failed = results.Count(r => r.Outcome == "Failed");
        sb.Append($"</Results><ResultSummary outcome=\"Completed\"><Counters total=\"{results.Length}\" passed=\"{passed}\" failed=\"{failed}\" notExecuted=\"0\" /></ResultSummary></TestRun>");
        return sb.ToString();
    }

    public static byte[] Bundle(string suite, string trx, string? register = Register, string commit = "f17f36c6")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("run.json", $$"""{"suite":"{{suite}}","environment":"Developer","commit":"{{commit}}","migrationVersion":"20261208151228_LoanRepaymentWaveD1","command":"dotnet test CRMS.slnx --filter X","ranAtUtc":"2026-12-07T09:00:00Z"}""");
            Add($"{suite}.trx", trx);
            if (register is not null) Add("traceability.md", register);
        }
        return ms.ToArray();
    }

    private const string Ns = "CRMS.Infrastructure.Tests.Posting.PostingOrchestratorTests.";

    [Fact]
    public async Task EVREG_a_run_is_imported_once_with_each_requirement_tied_to_its_test_run_and_fingerprinted_artefact()
    {
        var h = await CertificationHarness.StartAsync();
        var bytes = Bundle("CoreBankingPostingContract", Trx(
            (Ns + "CBS_001_and_CBS_R001_a_valid_posting", "Passed", null),
            (Ns + "Second_method_of_the_same_class", "Passed", null),
            (Ns + "CBS_006_the_same_source_twice_is_one_instruction", "Failed", "Expected 1 but was 2"),
            ("CRMS.Infrastructure.Tests.Certification.ActivationGateTests.UAT_033_with_the_switch_off_nothing_is_raised", "Passed", null),
            ("CRMS.Infrastructure.Tests.Other.SomeTest.Does_a_thing", "Passed", null)));

        ReleaseEvidenceImportResult imported;
        await using (var db = h.Ctx())
        {
            var r = await h.Evidence(db).ImportBundleAsync("CoreBankingPostingContract.evidence.zip", bytes, CertificationHarness.Maker, "Remi Risk");
            Assert.True(r.IsSuccess, r.Error);
            imported = r.Data!;
        }
        Assert.False(imported.AlreadyImported);
        // CBS-001 twice (two tests), CBS-R001 (named in the test, owned by the class's issue), CBS-006, UAT-033.
        Assert.Equal(5, imported.Lines);
        Assert.Equal(1, imported.Unmapped);

        await using (var db = h.Ctx())
        {
            var again = await h.Evidence(db).ImportBundleAsync("copy.zip", bytes, ApprovalHarness.FcMaker, "Femi");
            Assert.True(again.Data!.AlreadyImported);
            Assert.Equal(imported.RunId, again.Data.RunId);
        }

        await using var read = h.Ctx();
        var run = Assert.Single(await read.ReleaseTestRuns.AsNoTracking().ToListAsync());
        Assert.Equal(ReleaseTestRun.Sha256(bytes), run.ArtefactSha256);
        Assert.Equal((5, 4, 1), (run.Total, run.Passed, run.Failed));
        Assert.Equal("f17f36c6", run.Commit);
        Assert.Equal("20261208151228_LoanRepaymentWaveD1", run.MigrationVersion);
        Assert.True(h.Approvals.Storage.Files.ContainsKey(run.ArtefactPath));

        var lines = await read.ReleaseEvidenceRecords.AsNoTracking().ToListAsync();
        var cbs001 = Assert.Single(lines, l => l.RequirementId == "CBS-001" && l.TestId.EndsWith("CBS_001_and_CBS_R001_a_valid_posting"));
        Assert.Equal("LR-013", cbs001.Issue);
        Assert.Equal(ReleaseEvidenceOutcome.Pass, cbs001.Outcome);
        Assert.Equal("LR-013", Assert.Single(lines, l => l.RequirementId == "CBS-R001").Issue);
        Assert.Equal(run.Id, cbs001.TestRunId);
        Assert.Equal(run.ArtefactSha256, cbs001.ArtefactSha256);
        Assert.Equal("Developer", cbs001.Environment);
        Assert.Contains(lines, l => l.RequirementId == "CBS-001" && l.TestId.EndsWith("Second_method_of_the_same_class"));
        var failed = Assert.Single(lines, l => l.RequirementId == "CBS-006");
        Assert.Equal(ReleaseEvidenceOutcome.Fail, failed.Outcome);
        Assert.Contains("Expected 1 but was 2", failed.Difference);
        var uat = Assert.Single(lines, l => l.RequirementId == "UAT-033");
        Assert.Equal("LR-020", uat.Issue);
        Assert.All(lines, l => Assert.Equal(ReleaseReviewStatus.AwaitingReview, l.ReviewStatus));
    }

    [Fact]
    public async Task EVREG_a_second_person_reviews_a_run_and_every_line_takes_the_review()
    {
        var h = await CertificationHarness.StartAsync();
        Guid runId;
        await using (var db = h.Ctx())
            runId = (await h.Evidence(db).ImportBundleAsync("b.zip", Bundle("CoreBankingPostingContract",
                Trx((Ns + "CBS_006_a", "Passed", null))), CertificationHarness.Maker, "Remi Risk")).Data!.RunId;

        await using (var db = h.Ctx())
        {
            var svc = h.Evidence(db);
            Assert.False((await svc.ReviewRunAsync(runId, true, null, CertificationHarness.Maker, "Remi Risk")).IsSuccess);
            Assert.False((await svc.ReviewRunAsync(runId, true, null, ApprovalHarness.Admin, "Ade Admin")).IsSuccess);
            Assert.False((await svc.ReviewRunAsync(runId, false, null, ApprovalHarness.IcChecker, "Ifa")).IsSuccess);
            Assert.True((await svc.ReviewRunAsync(runId, true, "Checked against the TRX", ApprovalHarness.IcChecker, "Ifa IC Checker")).IsSuccess);
        }
        await using var read = h.Ctx();
        var run = await read.ReleaseTestRuns.AsNoTracking().SingleAsync();
        Assert.Equal(ReleaseReviewStatus.Accepted, run.ReviewStatus);
        Assert.Equal(ApprovalHarness.IcChecker, run.ReviewedByUserId);
        var line = await read.ReleaseEvidenceRecords.AsNoTracking().SingleAsync();
        Assert.Equal(ReleaseReviewStatus.Accepted, line.ReviewStatus);
        Assert.Equal("Ifa IC Checker", line.ReviewedByName);
        Assert.Equal(h.Clock.Now, line.ReviewedAt);
    }

    [Fact]
    public async Task EVREG_a_stored_artefact_is_fingerprinted_again_on_demand_and_a_changed_file_is_found()
    {
        var h = await CertificationHarness.StartAsync();
        Guid runId;
        await using (var db = h.Ctx())
            runId = (await h.Evidence(db).ImportBundleAsync("b.zip", Bundle("FinancialReversal", Trx((Ns + "CBS_006_x", "Passed", null))),
                CertificationHarness.Maker, "Remi Risk")).Data!.RunId;

        await using (var db = h.Ctx())
        {
            var ok = await h.Evidence(db).VerifyArtefactAsync(runId, null, ApprovalHarness.Auditor);
            Assert.True(ok.Data!.Matches);
        }
        var path = h.Approvals.Storage.Files.Keys.Single(k => k.StartsWith(ReleaseEvidenceService.Container));
        h.Approvals.Storage.Tamper(path);
        await using (var db = h.Ctx())
        {
            var changed = await h.Evidence(db).VerifyArtefactAsync(runId, null, ApprovalHarness.Auditor);
            Assert.False(changed.Data!.Matches);
            Assert.NotEqual(changed.Data.Stored, changed.Data.Recomputed);
        }
    }

    [Fact]
    public async Task EVREG_UAT_evidence_is_recorded_by_hand_with_its_artefact_expected_actual_and_difference_and_reviewed_by_someone_else()
    {
        var h = await CertificationHarness.StartAsync();
        await using var db = h.Ctx();
        var svc = h.Evidence(db);
        var noDiff = await svc.RecordManualAsync("LR-020", "UAT-014", "UAT-014", "UAT", "f17f36c6", null, "Unknown outcome held", "Posted twice", null,
            ReleaseEvidenceOutcome.Fail, "uat-014.png", [1, 2, 3], null, CertificationHarness.Maker, "Remi Risk");
        Assert.False(noDiff.IsSuccess);
        var noFile = await svc.RecordManualAsync("LR-020", "UAT-014", "UAT-014", "UAT", "f17f36c6", null, "Held", "Held", null,
            ReleaseEvidenceOutcome.Pass, "uat-014.png", [], null, CertificationHarness.Maker, "Remi Risk");
        Assert.False(noFile.IsSuccess);

        var made = await svc.RecordManualAsync("lr-020", "uat-014", "UAT-014", "UAT", "f17f36c6", "20261208151228_LoanRepaymentWaveD1",
            "Unknown outcome held", "Held as Unknown; read-back resolved it", null, ReleaseEvidenceOutcome.Pass, "uat-014.png", [1, 2, 3], null,
            CertificationHarness.Maker, "Remi Risk");
        Assert.True(made.IsSuccess, made.Error);
        Assert.Equal("LR-020", made.Data!.Issue);
        Assert.Equal("UAT-014", made.Data.RequirementId);
        Assert.Equal(ReleaseTestRun.Sha256([1, 2, 3]), made.Data.ArtefactSha256);
        Assert.False((await svc.ReviewEvidenceAsync(made.Data.Id, true, null, CertificationHarness.Maker, "Remi Risk")).IsSuccess);
        Assert.True((await svc.ReviewEvidenceAsync(made.Data.Id, true, null, ApprovalHarness.FcChecker, "Funmi")).IsSuccess);
        var found = await svc.SearchAsync("LR-020", "UAT-014", null, ApprovalHarness.Auditor);
        Assert.Equal("Accepted", Assert.Single(found.Data!).ReviewStatus);
    }

    [Fact]
    public void EVREG_requirement_ids_are_read_from_test_names_and_from_the_registers_test_column()
    {
        Assert.Equal(["UAT-033"], RequirementMap.IdsInName("UAT_033_with_the_switch_off"));
        Assert.Equal(["GATE-G8"], RequirementMap.IdsInName("GATE_G8_comes_last"));
        Assert.Equal(["RC-001", "RC-007"], RequirementMap.IdsInName("RC_001_and_RC_007_a_cancellation"));
        Assert.Equal(["SW-5"], RequirementMap.IdsInName("SW_5_with_historical_onboarding_off"));
        Assert.Equal(["CBS-R001"], RequirementMap.IdsInName("CBS_R001_a_success_answer"));
        Assert.Equal(["DOD-16"], RequirementMap.IdsInName("DOD_16_in_production"));
        Assert.Empty(RequirementMap.IdsInName("Seeder_registers_every_switch_off"));

        var map = RequirementMap.FromRegister(Register);
        Assert.Equal(3, map.RowCount);
        Assert.Contains(new RequirementRef("LR-013", "CBS-006"), map.For(Ns + "CBS_006_anything_at_all"));
        Assert.Contains(new RequirementRef("LR-013", "CBS-001"), map.For(Ns + "Second_method_of_the_same_class"));
        Assert.Empty(map.For("X.Y.OtherTests.Second_method_of_the_same_class"));
    }

    [Fact]
    public async Task EVREG_the_real_traceability_register_maps_its_named_tests_to_their_requirements()
    {
        var root = ReleaseSuiteManifestTests.RepoRoot();
        var map = RequirementMap.FromRegister(await File.ReadAllTextAsync(Path.Combine(root, "docs", "loan-repayment", "traceability.md")));
        Assert.True(map.RowCount > 1000, $"Only {map.RowCount} rows read.");
        Assert.Contains(new RequirementRef("LR-020", "SW-6"),
            map.For("CRMS.Infrastructure.Tests.Corrections.ReversalTests.FINANCIAL_REVERSAL_ENABLED_off_refuses_every_request_and_holds_an_approved_one"));
    }

    [Fact]
    public async Task EVREG_a_bundle_without_its_run_description_or_results_is_refused()
    {
        var h = await CertificationHarness.StartAsync();
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("readme.txt");
        await using var db = h.Ctx();
        var r = await h.Evidence(db).ImportBundleAsync("bad.zip", ms.ToArray(), CertificationHarness.Maker, "Remi Risk");
        Assert.False(r.IsSuccess);
        var notZip = await h.Evidence(db).ImportBundleAsync("bad.zip", [1, 2, 3, 4], CertificationHarness.Maker, "Remi Risk");
        Assert.False(notZip.IsSuccess);
        Assert.Equal(0, await db.ReleaseTestRuns.CountAsync());
    }
}
