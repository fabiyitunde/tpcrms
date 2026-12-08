using System.Text.RegularExpressions;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Historical;

// Step 3 of CRMS-LR-015 H-FLOW: collect the evidence. The portal is an evidence source only (its §1 matrix on CRMSQA#19): it
// cannot supply a facility id, interest, charges, repayments or balances, and nothing in its pack ever moves a figure.

/// <summary>
/// Receives the portal's evidence pack for one FAC and season (H-PACK, H3), by API or as a file an officer uploads. The pack is
/// checked against its schema: every record has a stable id used once in the pack, a known type, an amount of at most two
/// decimals, a date, a SHA-256 evidence hash, and a maker who is not its checker; and the pack hash must be the SHA-256 the
/// CRMS computes from the records (<see cref="HistoricalHashing.PackHash"/>). Unique on (source, pack id): the same pack again
/// is a duplicate and changes nothing; the same id with other content is refused. The pack is matched to the FAC's onboardings
/// by FAC id, season and programme only, never a name. A changed pack (a new hash) on an onboarding whose snapshot was put
/// forward for certification needs a new certification (HIST-023).
/// </summary>
public record ReceiveHistoricalEvidencePackCommand(HistoricalEvidencePackInput Pack, string BodySha256, string Via, string ReceivedBy,
    byte[]? FileContent = null, string? FileName = null) : IRequest<ApplicationResult<HistoricalEvidencePackResultDto>>;

public class ReceiveHistoricalEvidencePackHandler : IRequestHandler<ReceiveHistoricalEvidencePackCommand, ApplicationResult<HistoricalEvidencePackResultDto>>
{
    public const string ConflictPrefix = "conflict: ";
    public const string InvalidPrefix = "invalid: ";
    public const int MaxRecords = 5000;
    private static readonly Regex Currency = new("^[A-Z]{3}$", RegexOptions.Compiled);

    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IFinancialSwitches _switches;
    private readonly IFileStorageService _files;

    public ReceiveHistoricalEvidencePackHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IFinancialSwitches switches,
        IFileStorageService files)
    {
        _repo = repo;
        _svc = svc;
        _switches = switches;
        _files = files;
    }

    /// <summary>Every problem with the pack's shape, or none.</summary>
    public static List<string> Validate(HistoricalEvidencePackInput p)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(p.Source)) errors.Add("source is required.");
        if (string.IsNullOrWhiteSpace(p.PackId) || p.PackId.Trim().Length > 100) errors.Add("packId is required (at most 100 characters).");
        if (string.IsNullOrWhiteSpace(p.FacId)) errors.Add("facId is required.");
        if (string.IsNullOrWhiteSpace(p.Programme)) errors.Add("programme is required.");
        if (string.IsNullOrWhiteSpace(p.Season)) errors.Add("season is required.");
        if (!HistoricalHashing.IsSha256Hex(p.PackHash)) errors.Add("packHash must be a SHA-256 (64 hex characters).");
        if (p.Records is null || p.Records.Count == 0) errors.Add("records must hold at least one record.");
        else if (p.Records.Count > MaxRecords) errors.Add($"A pack holds at most {MaxRecords} records.");
        if (errors.Count > 0) return errors;

        foreach (var dup in p.Records!.GroupBy(r => r.SourceRecordId?.Trim() ?? "").Where(g => g.Count() > 1))
            errors.Add($"Record {dup.Key} appears {dup.Count()} times; each record is sent once.");
        var i = 0;
        foreach (var r in p.Records)
        {
            i++;
            var at = string.IsNullOrWhiteSpace(r.SourceRecordId) ? $"record {i}" : $"record {r.SourceRecordId}";
            if (string.IsNullOrWhiteSpace(r.SourceRecordId) || r.SourceRecordId.Trim().Length > 100)
                errors.Add($"{at}: sourceRecordId is required (at most 100 characters).");
            if (!HistoricalEvidenceRecordTypes.All.Contains(r.RecordType?.Trim().ToUpperInvariant() ?? ""))
                errors.Add($"{at}: recordType must be one of {string.Join(", ", HistoricalEvidenceRecordTypes.All)}.");
            if (r.Amount < 0 || decimal.Round(r.Amount, 2) != r.Amount)
                errors.Add($"{at}: amount must be zero or more, with at most two decimal places.");
            if (r.Date is null)
                errors.Add($"{at}: date is required.");
            if (!string.IsNullOrWhiteSpace(r.Currency) && !Currency.IsMatch(r.Currency.Trim().ToUpperInvariant()))
                errors.Add($"{at}: currency must be a three-letter code.");
            if (!HistoricalHashing.IsSha256Hex(r.EvidenceHash))
                errors.Add($"{at}: evidenceHash must be a SHA-256 (64 hex characters).");
            if (!string.IsNullOrWhiteSpace(r.Maker) && string.Equals(r.Maker.Trim(), r.Checker?.Trim(), StringComparison.OrdinalIgnoreCase))
                errors.Add($"{at}: the maker and the checker are the same person.");
            if (!string.IsNullOrWhiteSpace(r.Classification) && r.Classification.Trim().ToUpperInvariant() is not ("HFC-003" or "HFC-006"))
                errors.Add($"{at}: classification, when given, is HFC-003 or HFC-006.");
        }
        if (errors.Count == 0)
        {
            var computed = HistoricalHashing.PackHash(p.Records.Select(r =>
                (r.SourceRecordId, r.RecordType, r.Amount, r.Date!.Value, r.CbsReference, r.EvidenceHash)));
            if (!string.Equals(computed, p.PackHash.Trim(), StringComparison.OrdinalIgnoreCase))
                errors.Add($"packHash does not match the records: the CRMS computes {computed}.");
        }
        return errors;
    }

    public async Task<ApplicationResult<HistoricalEvidencePackResultDto>> Handle(ReceiveHistoricalEvidencePackCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<HistoricalEvidencePackResultDto> Fail(string e) => ApplicationResult<HistoricalEvidencePackResultDto>.Failure(e);
        var p = c.Pack;
        var errors = Validate(p);
        if (errors.Count > 0)
            return Fail(InvalidPrefix + string.Join(" ", errors.Take(20)));
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, SwitchProgrammes.Of(FacilityTrack.Rhshf, p.Programme), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);

        var seen = await _repo.GetPackBySourceIdAsync(p.Source, p.PackId, ct);
        if (seen is not null)
            return Same(seen, c.BodySha256, p.PackHash);

        var now = _svc.Now;
        var pack = HistoricalEvidencePack.Receive(p.Source, p.PackId, p.FacId, p.Programme, p.Season, p.CutoverAt?.ToUniversalTime(), p.PackHash,
            c.BodySha256, c.Via, c.ReceivedBy, now,
            p.Records.Select(r => new HistoricalEvidenceRecordDraft(r.SourceRecordId, r.RecordType, r.Amount, r.Currency ?? "NGN", r.Date!.Value,
                r.CbsReference, r.Maker, r.Checker, r.EvidenceHash, r.Classification, r.AfterCutover, r.FacId, r.Programme, r.Season,
                r.EopReference, r.CreditCaseReference, r.Purpose)));
        if (c.FileContent is { Length: > 0 } file)
            pack.KeepFile(await _files.UploadAsync("historical-evidence", $"{pack.Source}/{pack.Id:N}/{SafeName(c.FileName ?? "pack.json")}", file,
                "application/json", ct));
        await _repo.AddPackAsync(pack, ct);

        // Matched on the FAC id, season and programme only (H-ID).
        var onboardings = (await _repo.GetByFacAsync(pack.FacId, pack.Season, pack.Programme, ct)).Where(o => !o.IsClosed).ToList();
        var recertify = new List<string>();
        foreach (var o in onboardings)
        {
            var before = o.CurrentPackId is { } old ? (await _repo.GetPackAsync(old, ct))?.PackHash : null;
            o.AttachPack(pack.Id, pack.Records.Select(r => r.EopReference).FirstOrDefault(e => e is not null), now);
            pack.LinkOnboarding(o.Id);
            await _svc.AuditAsync(o, "EvidenceReceived",
                $"Pack {pack.Source}/{pack.PackId} ({pack.Records.Count} records, hash {pack.PackHash[..12]}...) received {c.Via} from {c.ReceivedBy}.",
                null, c.ReceivedBy, ct);
            if (before is not null && before != pack.PackHash
                && o.Status is HistoricalOnboardingStatus.CertificationPending or HistoricalOnboardingStatus.Certified or HistoricalOnboardingStatus.ReadyForCertification)
            {
                await HistoricalCertificationSteps.SupersedeAsync(_repo, _svc, o,
                    $"The portal's evidence pack changed (hash {before[..12]}... to {pack.PackHash[..12]}...): the opening balance must be reconstructed and certified again.",
                    null, c.ReceivedBy, ct);
                recertify.Add(o.Reference);
            }
        }
        // No onboarding for the FAC and season yet: the pack waits, and the first reconstruction of a facility discovered for
        // them later picks it up.

        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            var won = await _repo.GetPackBySourceIdAsync(p.Source, p.PackId, ct);
            return won is null ? Fail("The pack could not be recorded. Send it again.") : Same(won, c.BodySha256, p.PackHash);
        }
        return ApplicationResult<HistoricalEvidencePackResultDto>.Success(new(pack.Source, pack.PackId, false, pack.PackHash, pack.Records.Count,
            pack.Records.Count(r => r.AfterCutover), onboardings.Select(o => o.Reference).ToList(), recertify));
    }

    private static ApplicationResult<HistoricalEvidencePackResultDto> Same(HistoricalEvidencePack seen, string bodySha256, string packHash) =>
        seen.BodySha256 == bodySha256 || string.Equals(seen.PackHash, packHash.Trim(), StringComparison.OrdinalIgnoreCase)
            ? ApplicationResult<HistoricalEvidencePackResultDto>.Success(new(seen.Source, seen.PackId, true, seen.PackHash, seen.Records.Count,
                seen.Records.Count(r => r.AfterCutover), [], []))
            : ApplicationResult<HistoricalEvidencePackResultDto>.Failure(
                $"{ConflictPrefix}Pack {seen.Source}/{seen.PackId} was already received with other content. A changed pack is sent under a new pack id.");

    internal static string SafeName(string name) => Regex.Replace(Path.GetFileName(name), "[^A-Za-z0-9._-]", "_");
}

/// <summary>
/// Keeps one evidence record's file (H-PACK): its SHA-256 must be the evidence hash the record was sent with, so the file kept
/// is the one the pack's hash covers. The same file again is answered as kept; a different file is refused.
/// </summary>
public record AttachHistoricalEvidenceFileCommand(string Source, string PackId, string SourceRecordId, byte[] Content, string FileName,
    string ContentType, string AttachedBy) : IRequest<ApplicationResult<string>>;

public class AttachHistoricalEvidenceFileHandler : IRequestHandler<AttachHistoricalEvidenceFileCommand, ApplicationResult<string>>
{
    public const int MaxBytes = 20 * 1024 * 1024;
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly IFileStorageService _files;

    public AttachHistoricalEvidenceFileHandler(IHistoricalOnboardingRepository repo, IFinancialSwitches switches, IFileStorageService files)
    {
        _repo = repo;
        _switches = switches;
        _files = files;
    }

    public async Task<ApplicationResult<string>> Handle(AttachHistoricalEvidenceFileCommand c, CancellationToken ct = default)
    {
        if (c.Content is not { Length: > 0 } || c.Content.Length > MaxBytes)
            return ApplicationResult<string>.Failure(ReceiveHistoricalEvidencePackHandler.InvalidPrefix + "The file is empty or larger than 20 MB.");
        if (!await _switches.SwitchedOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, ct))
            return ApplicationResult<string>.Failure(HistoricalOnboardingSteps.Off);
        var pack = await _repo.GetPackBySourceIdAsync(c.Source, c.PackId, ct);
        var record = pack?.Records.FirstOrDefault(r => r.SourceRecordId == c.SourceRecordId.Trim());
        if (record is null)
            return ApplicationResult<string>.Failure("No such record in that pack.");
        var sha = HistoricalHashing.Sha256(c.Content);
        if (sha != record.EvidenceHash)
            return ApplicationResult<string>.Failure(ReceiveHistoricalEvidencePackHandler.InvalidPrefix +
                                                     $"The file's SHA-256 is {sha}; the record was sent with {record.EvidenceHash}.");
        if (record.FileStoragePath is not null)
            return ApplicationResult<string>.Success(sha);
        var path = await _files.UploadAsync("historical-evidence",
            $"{pack!.Source}/{pack.Id:N}/{ReceiveHistoricalEvidencePackHandler.SafeName(record.SourceRecordId)}-{ReceiveHistoricalEvidencePackHandler.SafeName(c.FileName)}",
            c.Content, string.IsNullOrWhiteSpace(c.ContentType) ? "application/octet-stream" : c.ContentType, ct);
        var kept = record.KeepFile(c.Content, path);
        if (kept.IsFailure)
            return ApplicationResult<string>.Failure(kept.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult<string>.Success(sha) : ApplicationResult<string>.Failure("The file could not be recorded. Send it again.");
    }
}
