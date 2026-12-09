using System.Security.Cryptography;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Certification;

public enum ReleaseEvidenceOutcome
{
    Pass,
    Fail,
    Blocked,
    NotRun,
}

public enum ReleaseReviewStatus
{
    AwaitingReview,
    Accepted,
    Rejected,
}

/// <summary>
/// One run of one release test suite (CRMS-LR-020 §15), imported from the evidence bundle the runner script produces
/// (scripts/run-release-suites.ps1): the suite, the environment, the build commit and migration version it ran on, its
/// counts, and the bundle itself stored and fingerprinted (SHA-256 of the bytes received). The same bundle imported twice
/// is the same run (unique fingerprint). A person other than the one who imported it reviews it.
/// </summary>
public class ReleaseTestRun : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public string Suite { get; private set; } = string.Empty;
    public string Environment { get; private set; } = string.Empty;
    public string Commit { get; private set; } = string.Empty;
    public string? MigrationVersion { get; private set; }
    /// <summary>The exact command the runner used, so the run can be reproduced.</summary>
    public string? Command { get; private set; }
    public DateTime RanAt { get; private set; }
    public int Total { get; private set; }
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }

    public string ArtefactFileName { get; private set; } = string.Empty;
    public string ArtefactPath { get; private set; } = string.Empty;
    public string ArtefactSha256 { get; private set; } = string.Empty;
    public long ArtefactSize { get; private set; }

    public Guid ImportedByUserId { get; private set; }
    public string ImportedByName { get; private set; } = string.Empty;
    public DateTime ImportedAt { get; private set; }

    public ReleaseReviewStatus ReviewStatus { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public string? ReviewedByName { get; private set; }
    public DateTime? ReviewedAt { get; private set; }
    public string? ReviewNote { get; private set; }

    public int Revision { get; private set; }

    public bool Succeeded => Failed == 0 && Total > 0;

    private ReleaseTestRun() { }

    public static Result<ReleaseTestRun> Import(string suite, string environment, string commit, string? migrationVersion, string? command,
        DateTime ranAt, int total, int passed, int failed, int skipped, string fileName, string path, string sha256, long size,
        Guid userId, string userName, DateTime nowUtc)
    {
        if (userId == Guid.Empty) return Result.Failure<ReleaseTestRun>("Sign in again.");
        if (string.IsNullOrWhiteSpace(suite)) return Result.Failure<ReleaseTestRun>("The bundle does not name its suite.");
        if (string.IsNullOrWhiteSpace(environment)) return Result.Failure<ReleaseTestRun>("The bundle does not name its environment.");
        if (string.IsNullOrWhiteSpace(commit)) return Result.Failure<ReleaseTestRun>("The bundle does not name the commit it ran on.");
        if (total < 0 || passed < 0 || failed < 0 || skipped < 0) return Result.Failure<ReleaseTestRun>("The bundle's counts are not valid.");
        var r = new ReleaseTestRun
        {
            Suite = suite.Trim(), Environment = environment.Trim(), Commit = commit.Trim(),
            MigrationVersion = string.IsNullOrWhiteSpace(migrationVersion) ? null : migrationVersion.Trim(),
            Command = string.IsNullOrWhiteSpace(command) ? null : command.Trim(),
            RanAt = ranAt, Total = total, Passed = passed, Failed = failed, Skipped = skipped,
            ArtefactFileName = fileName, ArtefactPath = path, ArtefactSha256 = sha256, ArtefactSize = size,
            ImportedByUserId = userId, ImportedByName = userName, ImportedAt = nowUtc,
            ReviewStatus = ReleaseReviewStatus.AwaitingReview, Revision = 1,
        };
        r.Reference = $"RUN-{nowUtc:yyyyMMdd}-{r.Id.ToString("N")[..8].ToUpperInvariant()}";
        r.SetAuditInfo(userName, isNew: true);
        return Result.Success(r);
    }

    /// <summary>A second person accepts or rejects the run as evidence.</summary>
    public Result Review(bool accept, string? note, Guid userId, string userName, DateTime nowUtc)
    {
        if (ReviewStatus != ReleaseReviewStatus.AwaitingReview)
            return Result.Failure($"The run was already {ReviewStatus.ToString().ToLowerInvariant()}.");
        if (userId == ImportedByUserId)
            return Result.Failure("The person who imported the run cannot review it. A second person must.");
        if (!accept && string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say why the run is rejected as evidence.");
        ReviewStatus = accept ? ReleaseReviewStatus.Accepted : ReleaseReviewStatus.Rejected;
        ReviewedByUserId = userId;
        ReviewedByName = userName;
        ReviewedAt = nowUtc;
        ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        Revision++;
        return Result.Success();
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

/// <summary>
/// One line of the release evidence register (CRMS-LR-020 §13): an issue's requirement, the test that proves it, where and
/// on what build and migration it ran, the expected and actual result, the difference, pass or fail, the evidence it rests
/// on (a stored, fingerprinted artefact), and who reviewed it when. A line comes either from an imported test run (one per
/// requirement each test names) or is recorded by hand for a UAT step, with its own artefact. Written once: a correction is
/// a new line that supersedes the old.
/// </summary>
public class ReleaseEvidenceRecord : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    /// <summary>"LR-013" (and the CRMSQA issue it is, #17), or blank where a test name gives an ID no issue owns alone.</summary>
    public string Issue { get; private set; } = string.Empty;
    public string RequirementId { get; private set; } = string.Empty;
    /// <summary>The test's full name, or the UAT step's ID.</summary>
    public string TestId { get; private set; } = string.Empty;
    public string? Suite { get; private set; }
    public Guid? TestRunId { get; private set; }
    public string Environment { get; private set; } = string.Empty;
    public string Commit { get; private set; } = string.Empty;
    public string? MigrationVersion { get; private set; }
    public string Expected { get; private set; } = string.Empty;
    public string Actual { get; private set; } = string.Empty;
    public string? Difference { get; private set; }
    public ReleaseEvidenceOutcome Outcome { get; private set; }
    /// <summary>The run reference and test, or the UAT artefact's name: what someone opens to see the evidence.</summary>
    public string EvidenceReference { get; private set; } = string.Empty;
    public string? ArtefactPath { get; private set; }
    public string ArtefactSha256 { get; private set; } = string.Empty;
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;
    public DateTime RecordedAt { get; private set; }
    public Guid? SupersedesId { get; private set; }

    public ReleaseReviewStatus ReviewStatus { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public string? ReviewedByName { get; private set; }
    /// <summary>The approval date the register asks for: when the reviewer accepted it.</summary>
    public DateTime? ReviewedAt { get; private set; }
    public string? ReviewNote { get; private set; }
    public int Revision { get; private set; }

    private ReleaseEvidenceRecord() { }

    /// <summary>A line from an imported run: one test, one requirement it names.</summary>
    public static ReleaseEvidenceRecord FromRun(ReleaseTestRun run, string issue, string requirementId, string testId,
        ReleaseEvidenceOutcome outcome, string? difference)
    {
        var r = new ReleaseEvidenceRecord
        {
            Issue = issue, RequirementId = requirementId, TestId = testId, Suite = run.Suite, TestRunId = run.Id,
            Environment = run.Environment, Commit = run.Commit, MigrationVersion = run.MigrationVersion,
            Expected = "The test passes.", Actual = outcome switch
            {
                ReleaseEvidenceOutcome.Pass => "Passed.",
                ReleaseEvidenceOutcome.Fail => "Failed.",
                ReleaseEvidenceOutcome.NotRun => "Did not run (skipped).",
                _ => "Blocked.",
            },
            Difference = string.IsNullOrWhiteSpace(difference) ? (outcome == ReleaseEvidenceOutcome.Pass ? "None." : null) : Trim(difference, 1000),
            Outcome = outcome,
            EvidenceReference = $"{run.Reference} / {testId}",
            ArtefactPath = run.ArtefactPath, ArtefactSha256 = run.ArtefactSha256,
            RecordedByUserId = run.ImportedByUserId, RecordedByName = run.ImportedByName, RecordedAt = run.ImportedAt,
            ReviewStatus = ReleaseReviewStatus.AwaitingReview, Revision = 1,
        };
        r.Reference = $"EV-{run.ImportedAt:yyyyMMdd}-{r.Id.ToString("N")[..8].ToUpperInvariant()}";
        r.SetAuditInfo(run.ImportedByName, isNew: true);
        return r;
    }

    /// <summary>A line recorded by hand (a UAT step on staging), with its own artefact.</summary>
    public static Result<ReleaseEvidenceRecord> Manual(string issue, string requirementId, string testId, string environment, string commit,
        string? migrationVersion, string expected, string actual, string? difference, ReleaseEvidenceOutcome outcome,
        string artefactName, string artefactPath, string artefactSha256, Guid? supersedesId, Guid userId, string userName, DateTime nowUtc)
    {
        if (userId == Guid.Empty) return Result.Failure<ReleaseEvidenceRecord>("Sign in again.");
        if (string.IsNullOrWhiteSpace(requirementId)) return Result.Failure<ReleaseEvidenceRecord>("Name the requirement the evidence is for.");
        if (string.IsNullOrWhiteSpace(testId)) return Result.Failure<ReleaseEvidenceRecord>("Name the test or UAT step.");
        if (string.IsNullOrWhiteSpace(environment)) return Result.Failure<ReleaseEvidenceRecord>("Name the environment it ran in.");
        if (string.IsNullOrWhiteSpace(commit)) return Result.Failure<ReleaseEvidenceRecord>("Name the build or commit it ran on.");
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(actual))
            return Result.Failure<ReleaseEvidenceRecord>("Give the expected and the actual result.");
        if (outcome == ReleaseEvidenceOutcome.Fail && string.IsNullOrWhiteSpace(difference))
            return Result.Failure<ReleaseEvidenceRecord>("A failed result needs the difference.");
        if (string.IsNullOrWhiteSpace(artefactSha256)) return Result.Failure<ReleaseEvidenceRecord>("Attach the evidence.");
        var r = new ReleaseEvidenceRecord
        {
            Issue = issue?.Trim().ToUpperInvariant() ?? "", RequirementId = requirementId.Trim().ToUpperInvariant(), TestId = testId.Trim(),
            Environment = environment.Trim(), Commit = commit.Trim(), MigrationVersion = string.IsNullOrWhiteSpace(migrationVersion) ? null : migrationVersion.Trim(),
            Expected = Trim(expected, 2000), Actual = Trim(actual, 2000), Difference = string.IsNullOrWhiteSpace(difference) ? "None." : Trim(difference, 1000),
            Outcome = outcome, EvidenceReference = artefactName, ArtefactPath = artefactPath, ArtefactSha256 = artefactSha256,
            RecordedByUserId = userId, RecordedByName = userName, RecordedAt = nowUtc, SupersedesId = supersedesId,
            ReviewStatus = ReleaseReviewStatus.AwaitingReview, Revision = 1,
        };
        r.Reference = $"EV-{nowUtc:yyyyMMdd}-{r.Id.ToString("N")[..8].ToUpperInvariant()}";
        r.SetAuditInfo(userName, isNew: true);
        return Result.Success(r);
    }

    /// <summary>A second person accepts or rejects the line.</summary>
    public Result Review(bool accept, string? note, Guid userId, string userName, DateTime nowUtc)
    {
        if (ReviewStatus != ReleaseReviewStatus.AwaitingReview)
            return Result.Failure($"The evidence was already {ReviewStatus.ToString().ToLowerInvariant()}.");
        if (userId == RecordedByUserId)
            return Result.Failure("The person who recorded the evidence cannot review it. A second person must.");
        if (!accept && string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say why the evidence is rejected.");
        ReviewStatus = accept ? ReleaseReviewStatus.Accepted : ReleaseReviewStatus.Rejected;
        ReviewedByUserId = userId;
        ReviewedByName = userName;
        ReviewedAt = nowUtc;
        ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        Revision++;
        return Result.Success();
    }

    private static string Trim(string s, int max) => s.Length <= max ? s.Trim() : s[..max].Trim();
}
