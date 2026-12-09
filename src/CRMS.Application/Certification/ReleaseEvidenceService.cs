using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;

namespace CRMS.Application.Certification;

/// <summary>One test result read from a TRX file.</summary>
public sealed record TrxResult(string TestName, ReleaseEvidenceOutcome Outcome, string? Message);

/// <summary>
/// What the release runner writes for one suite (scripts/run-release-suites.ps1): <c>run.json</c> (suite, environment,
/// commit, migration, the command it ran), the suite's TRX results, and a copy of the traceability register it ran
/// against, zipped as <c>&lt;suite&gt;.evidence.zip</c>.
/// </summary>
public sealed record ReleaseEvidenceBundle(
    string Suite, string Environment, string Commit, string? MigrationVersion, string? Command, DateTime RanAt,
    int Total, int Passed, int Failed, int Skipped, IReadOnlyList<TrxResult> Results, string? Register)
{
    private sealed record RunJson(string? Suite, string? Environment, string? Commit, string? MigrationVersion, string? Command, DateTime? RanAtUtc);

    public static Domain.Common.Result<ReleaseEvidenceBundle> Read(byte[] zip)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var runEntry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("run.json", StringComparison.OrdinalIgnoreCase));
            // One TRX per test project the suite touched.
            var trxEntries = archive.Entries.Where(e => e.FullName.EndsWith(".trx", StringComparison.OrdinalIgnoreCase)).ToList();
            if (runEntry is null || trxEntries.Count == 0)
                return Domain.Common.Result.Failure<ReleaseEvidenceBundle>("The bundle must hold run.json and the suite's .trx file, as the release runner writes them.");
            var run = JsonSerializer.Deserialize<RunJson>(ReadText(runEntry), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                      ?? new RunJson(null, null, null, null, null, null);
            var regEntry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("traceability.md", StringComparison.OrdinalIgnoreCase));
            int total = 0, passed = 0, failed = 0, skipped = 0;
            var results = new List<TrxResult>();
            foreach (var entry in trxEntries)
            {
                var trx = ParseTrx(ReadText(entry));
                total += trx.Total; passed += trx.Passed; failed += trx.Failed; skipped += trx.Skipped;
                results.AddRange(trx.Results);
            }
            return Domain.Common.Result.Success(new ReleaseEvidenceBundle(run.Suite ?? "", run.Environment ?? "", run.Commit ?? "", run.MigrationVersion,
                run.Command, run.RanAtUtc ?? DateTime.MinValue, total, passed, failed, skipped, results,
                regEntry is null ? null : ReadText(regEntry)));
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or System.Xml.XmlException)
        {
            return Domain.Common.Result.Failure<ReleaseEvidenceBundle>("The file is not a release evidence bundle: " + ex.Message);
        }
    }

    private static string ReadText(ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    /// <summary>Reads a TRX file: every UnitTestResult and the summary counters.</summary>
    public static (int Total, int Passed, int Failed, int Skipped, List<TrxResult> Results) ParseTrx(string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
        var results = doc.Descendants(ns + "UnitTestResult").Select(r =>
        {
            var outcome = (string?)r.Attribute("outcome") switch
            {
                "Passed" => ReleaseEvidenceOutcome.Pass,
                "Failed" or "Error" or "Timeout" or "Aborted" => ReleaseEvidenceOutcome.Fail,
                "NotExecuted" or "Inconclusive" => ReleaseEvidenceOutcome.NotRun,
                _ => ReleaseEvidenceOutcome.Blocked,
            };
            var message = r.Descendants(ns + "Message").FirstOrDefault()?.Value;
            return new TrxResult((string?)r.Attribute("testName") ?? "", outcome, message);
        }).Where(r => r.TestName.Length > 0).ToList();
        var counters = doc.Descendants(ns + "Counters").FirstOrDefault();
        int Count(string name, int fallback) => int.TryParse((string?)counters?.Attribute(name), out var n) ? n : fallback;
        var passed = Count("passed", results.Count(r => r.Outcome == ReleaseEvidenceOutcome.Pass));
        var failed = Count("failed", results.Count(r => r.Outcome == ReleaseEvidenceOutcome.Fail));
        var skipped = Count("notExecuted", results.Count(r => r.Outcome == ReleaseEvidenceOutcome.NotRun));
        var total = Count("total", results.Count);
        return (total, passed, failed, skipped, results);
    }
}

public record ReleaseTestRunDto(Guid Id, string Reference, string Suite, string Environment, string Commit, string? MigrationVersion, string? Command,
    DateTime RanAt, int Total, int Passed, int Failed, int Skipped, string ArtefactFileName, string ArtefactSha256, long ArtefactSize,
    string ImportedBy, DateTime ImportedAt, string ReviewStatus, string? ReviewedBy, DateTime? ReviewedAt, string? ReviewNote, int EvidenceLines)
{
    public static ReleaseTestRunDto From(ReleaseTestRun r, int lines = 0) => new(r.Id, r.Reference, r.Suite, r.Environment, r.Commit, r.MigrationVersion,
        r.Command, r.RanAt, r.Total, r.Passed, r.Failed, r.Skipped, r.ArtefactFileName, r.ArtefactSha256, r.ArtefactSize, r.ImportedByName, r.ImportedAt,
        r.ReviewStatus.ToString(), r.ReviewedByName, r.ReviewedAt, r.ReviewNote, lines);
}

public record ReleaseEvidenceDto(Guid Id, string Reference, string Issue, string RequirementId, string TestId, string? Suite, Guid? TestRunId,
    string Environment, string Commit, string? MigrationVersion, string Expected, string Actual, string? Difference, string Outcome,
    string EvidenceReference, string ArtefactSha256, string RecordedBy, DateTime RecordedAt, string ReviewStatus, string? ReviewedBy, DateTime? ReviewedAt,
    Guid? SupersedesId)
{
    public static ReleaseEvidenceDto From(ReleaseEvidenceRecord r) => new(r.Id, r.Reference, r.Issue, r.RequirementId, r.TestId, r.Suite, r.TestRunId,
        r.Environment, r.Commit, r.MigrationVersion, r.Expected, r.Actual, r.Difference, r.Outcome.ToString(), r.EvidenceReference, r.ArtefactSha256,
        r.RecordedByName, r.RecordedAt, r.ReviewStatus.ToString(), r.ReviewedByName, r.ReviewedAt, r.SupersedesId);
}

public record ReleaseEvidenceImportResult(Guid RunId, string Reference, bool AlreadyImported, int Lines, int Unmapped);

/// <summary>The outcome of re-reading a stored artefact and fingerprinting it again.</summary>
public record ArtefactCheck(bool Matches, string Stored, string Recomputed);

/// <summary>
/// The release evidence register (CRMS-LR-020 §13, EVREG): imports a suite's evidence bundle (the bundle stored and
/// fingerprinted with SHA-256, the run recorded, one evidence line per requirement each test proves), records UAT
/// evidence by hand with its own artefact, has a second person review each, and re-checks any stored artefact's
/// fingerprint on demand. Every line names issue, requirement, test, environment, commit, migration, expected, actual,
/// difference, pass or fail, evidence reference, reviewer and approval date.
/// </summary>
public class ReleaseEvidenceService
{
    public const string Container = "release-evidence";
    public const long MaxBytes = 50 * 1024 * 1024;

    private readonly IReleaseCertificationRepository _repo;
    private readonly IFileStorageService _storage;
    private readonly IRoleRepository _roles;
    private readonly AuditService? _audit;
    private readonly TimeProvider _clock;

    public ReleaseEvidenceService(IReleaseCertificationRepository repo, IFileStorageService storage, IRoleRepository roles,
        AuditService? audit = null, TimeProvider? clock = null)
    {
        _repo = repo;
        _storage = storage;
        _roles = roles;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<List<string>> RolesAsync(Guid userId, CancellationToken ct) =>
        (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    /// <summary>
    /// Imports one suite's bundle. The same bytes again are the same run. Requirements are mapped with the register inside
    /// the bundle (the one the run was made against), or <paramref name="register"/> when the bundle carries none.
    /// </summary>
    public async Task<ApplicationResult<ReleaseEvidenceImportResult>> ImportBundleAsync(string fileName, byte[] content, Guid userId, string userName,
        string? register = null, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return ApplicationResult<ReleaseEvidenceImportResult>.Failure("You cannot import release evidence.");
        if (content is null || content.Length == 0) return ApplicationResult<ReleaseEvidenceImportResult>.Failure("The file is empty.");
        if (content.Length > MaxBytes) return ApplicationResult<ReleaseEvidenceImportResult>.Failure("The file is larger than 50 MB.");

        // The fingerprint is taken from the bytes as received, before they go anywhere.
        var sha = ReleaseTestRun.Sha256(content);
        if (await _repo.FindRunByFingerprintAsync(sha, ct) is { } existing)
            return ApplicationResult<ReleaseEvidenceImportResult>.Success(new(existing.Id, existing.Reference, true, 0, 0));

        var bundle = ReleaseEvidenceBundle.Read(content);
        if (bundle.IsFailure) return ApplicationResult<ReleaseEvidenceImportResult>.Failure(bundle.Error);
        var b = bundle.Value;

        var safeName = Path.GetFileName(fileName);
        var path = await _storage.UploadAsync(Container, $"runs/{sha}/{safeName}", content, "application/zip", ct);
        var run = ReleaseTestRun.Import(b.Suite, b.Environment, b.Commit, b.MigrationVersion, b.Command,
            b.RanAt == DateTime.MinValue ? Now : b.RanAt, b.Total, b.Passed, b.Failed, b.Skipped, safeName, path, sha, content.LongLength,
            userId, userName, Now);
        if (run.IsFailure) return ApplicationResult<ReleaseEvidenceImportResult>.Failure(run.Error);

        var map = RequirementMap.FromRegister(b.Register ?? register);
        var lines = new List<ReleaseEvidenceRecord>();
        var unmapped = 0;
        var seen = new HashSet<(string, string, string)>();
        foreach (var result in b.Results)
        {
            var reqs = map.For(result.TestName);
            if (reqs.Count == 0) { unmapped++; continue; }
            foreach (var req in reqs)
                if (seen.Add((req.Issue, req.Id, result.TestName)))
                    lines.Add(ReleaseEvidenceRecord.FromRun(run.Value, req.Issue, req.Id, result.TestName, result.Outcome, result.Message));
        }
        await _repo.AddRunAsync(run.Value, ct);
        await _repo.AddEvidenceAsync(lines, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            var winner = await _repo.FindRunByFingerprintAsync(sha, ct);
            return winner is null
                ? ApplicationResult<ReleaseEvidenceImportResult>.Failure("The run could not be saved. Try again.")
                : ApplicationResult<ReleaseEvidenceImportResult>.Success(new(winner.Id, winner.Reference, true, 0, 0));
        }
        await AuditAsync($"Imported release test run {run.Value.Reference} ({b.Suite}, {b.Passed}/{b.Total} passed, commit {b.Commit}, sha256 {sha}): " +
                         $"{lines.Count} evidence line(s).", run.Value.Id, run.Value.Reference, userId, userName, ct);
        return ApplicationResult<ReleaseEvidenceImportResult>.Success(new(run.Value.Id, run.Value.Reference, false, lines.Count, unmapped));
    }

    /// <summary>Records a UAT step's evidence by hand, with its artefact stored and fingerprinted.</summary>
    public async Task<ApplicationResult<ReleaseEvidenceDto>> RecordManualAsync(string issue, string requirementId, string testId, string environment,
        string commit, string? migrationVersion, string expected, string actual, string? difference, ReleaseEvidenceOutcome outcome,
        string artefactName, byte[] artefact, Guid? supersedesId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return ApplicationResult<ReleaseEvidenceDto>.Failure("You cannot record release evidence.");
        if (artefact is null || artefact.Length == 0) return ApplicationResult<ReleaseEvidenceDto>.Failure("Attach the evidence.");
        if (artefact.Length > MaxBytes) return ApplicationResult<ReleaseEvidenceDto>.Failure("The file is larger than 50 MB.");
        if (supersedesId is { } old && await _repo.GetEvidenceAsync(old, ct) is null)
            return ApplicationResult<ReleaseEvidenceDto>.Failure("The evidence it corrects cannot be found.");
        var sha = ReleaseTestRun.Sha256(artefact);
        var safeName = Path.GetFileName(artefactName);
        var path = await _storage.UploadAsync(Container, $"manual/{sha}/{safeName}", artefact, "application/octet-stream", ct);
        var made = ReleaseEvidenceRecord.Manual(issue, requirementId, testId, environment, commit, migrationVersion, expected, actual, difference, outcome,
            safeName, path, sha, supersedesId, userId, userName, Now);
        if (made.IsFailure) return ApplicationResult<ReleaseEvidenceDto>.Failure(made.Error);
        await _repo.AddEvidenceAsync([made.Value], ct);
        if (!await _repo.TrySaveAsync(ct)) return ApplicationResult<ReleaseEvidenceDto>.Failure("The evidence could not be saved. Try again.");
        await AuditAsync($"Recorded evidence {made.Value.Reference} for {made.Value.Issue} {made.Value.RequirementId} ({made.Value.Outcome}, sha256 {sha}).",
            made.Value.Id, made.Value.Reference, userId, userName, ct);
        return ApplicationResult<ReleaseEvidenceDto>.Success(ReleaseEvidenceDto.From(made.Value));
    }

    /// <summary>A second person reviews a run; every evidence line from it takes the same review.</summary>
    public async Task<ApplicationResult> ReviewRunAsync(Guid runId, bool accept, string? note, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Reviewers))
            return ApplicationResult.Failure("Only a risk manager or an IC or FC officer can review release evidence.");
        var run = await _repo.GetRunAsync(runId, ct);
        if (run is null) return ApplicationResult.Failure("Run not found.");
        var r = run.Review(accept, note, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        foreach (var line in await _repo.GetRunEvidenceAsync(runId, ct))
            if (line.ReviewStatus == ReleaseReviewStatus.AwaitingReview)
                line.Review(accept, note, userId, userName, Now);
        if (!await _repo.TrySaveAsync(ct)) return ApplicationResult.Failure("Someone reviewed this run a moment ago. Reload it.");
        await AuditAsync($"{(accept ? "Accepted" : "Rejected")} release test run {run.Reference}.", run.Id, run.Reference, userId, userName, ct);
        return ApplicationResult.Success();
    }

    public async Task<ApplicationResult> ReviewEvidenceAsync(Guid evidenceId, bool accept, string? note, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Reviewers))
            return ApplicationResult.Failure("Only a risk manager or an IC or FC officer can review release evidence.");
        var line = await _repo.GetEvidenceAsync(evidenceId, ct);
        if (line is null) return ApplicationResult.Failure("Evidence not found.");
        var r = line.Review(accept, note, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure("Someone reviewed this evidence a moment ago. Reload it.");
    }

    /// <summary>Reads a stored artefact back and fingerprints it again: proof it is the file that was recorded.</summary>
    public async Task<ApplicationResult<ArtefactCheck>> VerifyArtefactAsync(Guid? runId, Guid? evidenceId, Guid userId, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return ApplicationResult<ArtefactCheck>.Failure("You do not have access to release certification.");
        string? path; string stored;
        if (runId is { } rid)
        {
            var run = await _repo.GetRunAsync(rid, ct);
            if (run is null) return ApplicationResult<ArtefactCheck>.Failure("Run not found.");
            (path, stored) = (run.ArtefactPath, run.ArtefactSha256);
        }
        else if (evidenceId is { } eid)
        {
            var line = await _repo.GetEvidenceAsync(eid, ct);
            if (line is null) return ApplicationResult<ArtefactCheck>.Failure("Evidence not found.");
            (path, stored) = (line.ArtefactPath, line.ArtefactSha256);
        }
        else return ApplicationResult<ArtefactCheck>.Failure("Name a run or an evidence line.");
        if (string.IsNullOrWhiteSpace(path)) return ApplicationResult<ArtefactCheck>.Failure("No artefact is stored for it.");
        var bytes = await _storage.DownloadAsync(path, ct);
        var again = ReleaseTestRun.Sha256(bytes);
        return ApplicationResult<ArtefactCheck>.Success(new ArtefactCheck(again == stored, stored, again));
    }

    /// <summary>The artefact's bytes and name, for download; the download is audited.</summary>
    public async Task<ApplicationResult<(string Name, byte[] Content)>> DownloadAsync(Guid? runId, Guid? evidenceId, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return ApplicationResult<(string, byte[])>.Failure("You do not have access to release certification.");
        string? path; string name; string reference;
        if (runId is { } rid && await _repo.GetRunAsync(rid, ct) is { } run)
            (path, name, reference) = (run.ArtefactPath, run.ArtefactFileName, run.Reference);
        else if (evidenceId is { } eid && await _repo.GetEvidenceAsync(eid, ct) is { } line)
            (path, name, reference) = (line.ArtefactPath, line.EvidenceReference, line.Reference);
        else return ApplicationResult<(string, byte[])>.Failure("Not found.");
        if (string.IsNullOrWhiteSpace(path)) return ApplicationResult<(string, byte[])>.Failure("No artefact is stored for it.");
        var bytes = await _storage.DownloadAsync(path, ct);
        await AuditAsync($"Downloaded the evidence artefact of {reference}.", runId ?? evidenceId, reference, userId, userName, ct);
        return ApplicationResult<(string, byte[])>.Success((Path.GetFileName(name), bytes));
    }

    public async Task<ApplicationResult<List<ReleaseTestRunDto>>> ListRunsAsync(Guid userId, int take = 200, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return ApplicationResult<List<ReleaseTestRunDto>>.Failure("You do not have access to release certification.");
        var runs = await _repo.ListRunsAsync(take, ct);
        return ApplicationResult<List<ReleaseTestRunDto>>.Success(runs.Select(r => ReleaseTestRunDto.From(r)).ToList());
    }

    public async Task<ApplicationResult<List<ReleaseEvidenceDto>>> SearchAsync(string? issue, string? requirement, string? text, Guid userId,
        int take = 500, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return ApplicationResult<List<ReleaseEvidenceDto>>.Failure("You do not have access to release certification.");
        var lines = await _repo.SearchEvidenceAsync(issue, requirement, text, take, ct);
        return ApplicationResult<List<ReleaseEvidenceDto>>.Success(lines.Select(ReleaseEvidenceDto.From).ToList());
    }

    private async Task AuditAsync(string what, Guid? id, string? reference, Guid userId, string userName, CancellationToken ct)
    {
        if (_audit is null) return;
        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration, what, "ReleaseEvidence", id, reference,
            userId, userName, null, null, ct: ct);
    }
}
