using CRMS.Application.Integration;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Services.Integration;

/// <summary>
/// Resolves any canonical identifier to the facilities it names, with every identifier the integration keys on
/// (CRMS-LR-018 §5, INT-005). Reads the authoritative records only (facilities, cases, the mirror, schedules and the borrower
/// cross-reference); writes nothing. Each match stays its own facility and borrower: nothing is merged, and no display name,
/// phone or contact detail is a key.
/// </summary>
public class CanonicalReferenceResolver : ICanonicalReferenceResolver
{
    private readonly CRMSDbContext _db;

    public CanonicalReferenceResolver(CRMSDbContext db) => _db = db;

    public async Task<CanonicalResolution> ResolveAsync(CanonicalIdentifierKind kind, string value, CancellationToken ct = default)
    {
        var ids = await FacilityIdsAsync(kind, (value ?? string.Empty).Trim(), ct);
        if (ids.Count == 0)
            return new CanonicalResolution(kind, value ?? string.Empty, []);

        var facilities = await _db.CreditFacilities.AsNoTracking()
            .Where(f => ids.Contains(f.Id))
            .OrderBy(f => f.FacilityReference).ThenBy(f => f.Cycle)
            .ToListAsync(ct);

        // Sequential: one DbContext.
        var matches = new List<CanonicalReference>(facilities.Count);
        foreach (var f in facilities)
            matches.Add(await DescribeAsync(f, ct));
        return new CanonicalResolution(kind, value ?? string.Empty, matches);
    }

    private async Task<List<Guid>> FacilityIdsAsync(CanonicalIdentifierKind kind, string value, CancellationToken ct)
    {
        if (value.Length == 0)
            return [];
        var facilities = _db.CreditFacilities.AsNoTracking();
        switch (kind)
        {
            case CanonicalIdentifierKind.FacilityId:
                return Guid.TryParse(value, out var fid) ? await facilities.Where(f => f.Id == fid).Select(f => f.Id).ToListAsync(ct) : [];
            case CanonicalIdentifierKind.FacilityReference:
                return await facilities.Where(f => f.FacilityReference == value).Select(f => f.Id).ToListAsync(ct);
            case CanonicalIdentifierKind.CaseReference:
                return await facilities.Where(f => f.SourceReference == value).Select(f => f.Id).ToListAsync(ct);
            case CanonicalIdentifierKind.CreditApplicationId:
                return Guid.TryParse(value, out var sid) ? await facilities.Where(f => f.SourceId == sid).Select(f => f.Id).ToListAsync(ct) : [];
            case CanonicalIdentifierKind.OfferId:
                return Guid.TryParse(value, out var oid) ? await facilities.Where(f => f.OfferId == oid).Select(f => f.Id).ToListAsync(ct) : [];
            case CanonicalIdentifierKind.CbsLoanId:
                return long.TryParse(value, out var loan) ? await facilities.Where(f => f.CbsLoanId == loan).Select(f => f.Id).ToListAsync(ct) : [];
            case CanonicalIdentifierKind.CbsLoanAccountNumber:
                return await facilities.Where(f => f.CbsLoanAccountNumber == value).Select(f => f.Id).ToListAsync(ct);
            case CanonicalIdentifierKind.CbsClientId:
                return long.TryParse(value, out var client) ? await facilities.Where(f => f.CbsClientId == client).Select(f => f.Id).ToListAsync(ct) : [];
            case CanonicalIdentifierKind.ParticipantId:
            {
                var spellings = new[] { value, BorrowerPartyLink.NormaliseId(value), value.ToLowerInvariant(), value.ToUpperInvariant() }.Distinct().ToList();
                return await facilities.Where(f => f.BorrowerPartyId != null && spellings.Contains(f.BorrowerPartyId)).Select(f => f.Id).ToListAsync(ct);
            }
            case CanonicalIdentifierKind.PortalSubmissionId:
            {
                if (!Guid.TryParse(value, out var submission)) return [];
                var cases = await _db.RhshfCreditProfiles.AsNoTracking().Where(p => p.SubmissionId == submission).Select(p => p.Id).ToListAsync(ct);
                return await facilities.Where(f => f.Track == FacilityTrack.Rhshf && cases.Contains(f.SourceId)).Select(f => f.Id).ToListAsync(ct);
            }
            case CanonicalIdentifierKind.FinancialEventId:
                return Guid.TryParse(value, out var eid)
                    ? await _db.LoanFinancialEvents.AsNoTracking().Where(e => e.Id == eid).Select(e => e.FacilityId).Distinct().ToListAsync(ct)
                    : [];
            case CanonicalIdentifierKind.ScheduleVersionId:
                return Guid.TryParse(value, out var vid)
                    ? await _db.ScheduleVersions.AsNoTracking().Where(v => v.Id == vid).Select(v => v.FacilityId).Distinct().ToListAsync(ct)
                    : [];
            case CanonicalIdentifierKind.RepaymentTransactionReference:
            {
                // Core banking's transaction id is unique per loan only, so a bare number can name several loans: all are returned.
                var byExternal = await _db.LoanFinancialEvents.AsNoTracking().Where(e => e.ExternalId == value).Select(e => e.FacilityId).Distinct().ToListAsync(ct);
                if (long.TryParse(value, out var txn))
                    byExternal.AddRange(await _db.LoanFinancialEvents.AsNoTracking().Where(e => e.CbsTransactionId == txn).Select(e => e.FacilityId).Distinct().ToListAsync(ct));
                return byExternal.Distinct().ToList();
            }
            default:
                return [];
        }
    }

    private async Task<CanonicalReference> DescribeAsync(CreditFacility f, CancellationToken ct)
    {
        var source = CanonicalSourceSystems.Of(f.Track);
        var party = string.IsNullOrWhiteSpace(f.BorrowerPartyId) ? null : BorrowerPartyLink.NormaliseId(f.BorrowerPartyId);
        var link = party is null ? null : await _db.BorrowerPartyLinks.AsNoTracking()
            .Where(l => l.SourceSystem == source && l.ExternalPartyId == party).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        var schedule = await _db.ScheduleVersions.AsNoTracking()
            .Where(v => v.FacilityId == f.Id && v.Status == ScheduleVersionStatus.Active)
            .OrderByDescending(v => v.VersionNumber).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        var repaid = await _db.LoanFinancialEvents.AsNoTracking()
            .AnyAsync(e => e.FacilityId == f.Id && e.EventType == LoanFinancialEventType.Repayment && !e.IsReversed, ct);
        Guid? submission = f.Track == FacilityTrack.Rhshf
            ? await _db.RhshfCreditProfiles.AsNoTracking().Where(p => p.Id == f.SourceId).Select(p => (Guid?)p.SubmissionId).FirstOrDefaultAsync(ct)
            : null;

        return new CanonicalReference(
            FacilityId: f.Id,
            FacilityReference: f.FacilityReference,
            Track: f.Track.ToString(),
            Programme: SwitchProgrammes.Of(f.Track, f.Programme),
            ProgrammeCode: f.Programme,
            Season: f.Season,
            BorrowerKey: party is null ? null : $"{source}:{party}",
            SourceSystem: source,
            ParticipantId: party,
            LegalBorrowerType: f.BorrowerType.ToString(),
            BorrowerDisplayName: f.BorrowerPartyName,
            BorrowerLinkId: link,
            CreditApplicationId: f.SourceId,
            CaseReference: f.SourceReference,
            Cycle: f.Cycle,
            OfferId: f.OfferId,
            OfferVersion: f.OfferVersion,
            ProductId: f.ProductId,
            ProductCode: f.ProductCode,
            ProductVersion: f.ProductVersionNumber,
            CbsLoanId: f.CbsLoanId,
            CbsLoanAccountNumber: f.CbsLoanAccountNumber,
            CbsClientId: f.CbsClientId,
            PortalSubmissionId: submission,
            ActiveScheduleVersionId: schedule,
            FacilityStatus: f.Status.ToString(),
            LifecycleStage: CreditLifecycleMap.OfFacility(f, schedule is not null, repaid).ToString());
    }
}

/// <summary>
/// Records the canonical borrower link for a facility (CRMS-LR-018 INT-005, INT-006), behind CanonicalBorrowerLinks. A facility
/// whose participant is already tied to another core banking client, or whose client to another participant, is not linked: a
/// BorrowerIdentityConflict is raised in the exception register on that facility, once, and the existing link stays. The unique
/// indexes on the cross-reference decide a race between two writers.
/// </summary>
public class BorrowerPartyLinker : IBorrowerPartyLinker
{
    private readonly CRMSDbContext _db;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;
    private readonly ILogger<BorrowerPartyLinker> _logger;

    public BorrowerPartyLinker(CRMSDbContext db, IFinancialSwitches switches, ILogger<BorrowerPartyLinker> logger, TimeProvider? clock = null)
    {
        _db = db;
        _switches = switches;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public static string SubjectKey(string source, string party) => $"IDENT:{source}:{party}";

    public async Task<BorrowerLinkOutcome> LinkAsync(CreditFacility facility, CancellationToken ct = default)
    {
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CanonicalBorrowerLinks, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return BorrowerLinkOutcome.SwitchedOff;
        return await LinkSwitchedOnAsync(facility, ct);
    }

    /// <summary>The link itself, for a facility whose programme and product the caller has found the switch on for.</summary>
    private async Task<BorrowerLinkOutcome> LinkSwitchedOnAsync(CreditFacility facility, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(facility.BorrowerPartyId) || facility.CbsClientId is not { } client || client <= 0)
            return BorrowerLinkOutcome.NothingToLink;

        var source = CanonicalSourceSystems.Of(facility.Track);
        var party = BorrowerPartyLink.NormaliseId(facility.BorrowerPartyId);

        var outcome = await CompareAsync(facility, source, party, client, ct);
        if (outcome is not null)
            return outcome.Value;

        var link = BorrowerPartyLink.Create(source, party, facility.BorrowerType, client, SwitchProgrammes.Of(facility),
            facility.Id, facility.FacilityReference, _clock.GetUtcNow().UtcDateTime).Value;
        _db.BorrowerPartyLinks.Add(link);
        try
        {
            await _db.SaveChangesAsync(ct);
            return BorrowerLinkOutcome.Linked;
        }
        catch (DbUpdateException ex)
        {
            // Another writer linked first: the database refused the second row. Read what won and decide again.
            _logger.LogInformation(ex, "Borrower link for {Source}:{Party} lost a race; reading the link that won.", source, party);
            _db.Entry(link).State = EntityState.Detached;
            return await CompareAsync(facility, source, party, client, ct) ?? BorrowerLinkOutcome.AlreadyLinked;
        }
    }

    /// <summary>Null when nothing is recorded for either side yet; otherwise already linked, or a conflict (raised).</summary>
    private async Task<BorrowerLinkOutcome?> CompareAsync(CreditFacility facility, string source, string party, long client, CancellationToken ct)
    {
        var byParty = await _db.BorrowerPartyLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.SourceSystem == source && l.ExternalPartyId == party, ct);
        var byClient = await _db.BorrowerPartyLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.SourceSystem == source && l.CbsClientId == client, ct);
        if (byParty is null && byClient is null)
            return null;
        if (byParty is not null && byParty.CbsClientId == client && byParty.LegalBorrowerType == facility.BorrowerType)
            return BorrowerLinkOutcome.AlreadyLinked;

        var expected = byParty is not null
            ? $"{source} participant {party} is core banking client {byParty.CbsClientId} as {byParty.LegalBorrowerType} (since {byParty.FirstFacilityReference})"
            : $"core banking client {client} belongs to {source} participant {byClient!.ExternalPartyId} (since {byClient.FirstFacilityReference})";
        var actual = $"{facility.FacilityReference} books {source} participant {party} as client {client} ({facility.BorrowerType})";
        // Same participant, same client, only the kind of borrower differs: one borrower, labelled two ways. Nobody else's money is at
        // stake, so it is raised as a difference that holds nothing. Two borrowers on one identity (or one on two) do hold.
        var typeOnly = byParty is not null && byParty.CbsClientId == client && (byClient is null || byClient.Id == byParty.Id);
        await RaiseAsync(facility, SubjectKey(source, party), expected, actual,
            typeOnly ? ServicingExceptionType.BorrowerTypeDiffers : ServicingExceptionType.BorrowerIdentityConflict, ct);
        return BorrowerLinkOutcome.Conflict;
    }

    private async Task RaiseAsync(CreditFacility facility, string subjectKey, string expected, string actual, ServicingExceptionType type,
        CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var open = await _db.ServicingReconciliationExceptions
            .FirstOrDefaultAsync(x => x.FacilityId == facility.Id && x.ExceptionType == type
                                      && x.SubjectKey == subjectKey && x.Status == ServicingExceptionStatus.Open, ct);
        var detail = type == ServicingExceptionType.BorrowerTypeDiffers
            ? "The same borrower and core banking client are booked here as another kind of legal borrower. Nothing was changed; correct " +
              "the borrower type on whichever record is wrong. Repayments are not held."
            : "Two different legal borrowers would share one identity, or one borrower would have two. Nothing was linked or " +
              "merged; decide which mapping is right with the portal and core banking.";
        var severity = type == ServicingExceptionType.BorrowerTypeDiffers ? ServicingExceptionSeverity.Medium : ServicingExceptionSeverity.High;
        if (open is not null)
            open.SeenAgain(expected, actual, detail, severity, null, now);
        else
            _db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(facility.Id, facility.FacilityReference,
                type, severity, expected, actual, detail, null, now, "Operations", subjectKey));
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyDictionary<BorrowerLinkOutcome, int>> LinkAllAsync(CancellationToken ct = default)
    {
        var counts = Enum.GetValues<BorrowerLinkOutcome>().ToDictionary(o => o, _ => 0);
        var linkable = _db.CreditFacilities.AsNoTracking().Where(f => f.CbsClientId != null && f.BorrowerPartyId != null);
        // Every reconciliation run calls this: with the switch off for every programme, one count and nothing per facility.
        if (!await _switches.IsOnAnywhereAsync(FinancialSwitchNames.CanonicalBorrowerLinks, ct))
        {
            counts[BorrowerLinkOutcome.SwitchedOff] = await linkable.CountAsync(ct);
            return counts;
        }
        // One read of the facilities, and the switch read once per programme and product rather than once per facility.
        var facilities = await linkable.OrderBy(f => f.CreatedAt).ToListAsync(ct);
        var switchedOn = new Dictionary<(string? Programme, string? Product), bool>();
        foreach (var facility in facilities)
        {
            ct.ThrowIfCancellationRequested();
            var id = facility.Id;
            var scope = (SwitchProgrammes.Of(facility), facility.ProductCode);
            if (!switchedOn.TryGetValue(scope, out var on))
                switchedOn[scope] = on = await _switches.IsOnAsync(FinancialSwitchNames.CanonicalBorrowerLinks, scope.Item1, scope.Item2, ct);
            if (!on)
            {
                counts[BorrowerLinkOutcome.SwitchedOff]++;
                continue;
            }
            try
            {
                counts[await LinkSwitchedOnAsync(facility, ct)]++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One facility's failure never stops the rest; the next run tries it again.
                _logger.LogError(ex, "Borrower link for facility {FacilityId} failed", id);
                foreach (var e in _db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
                    e.State = EntityState.Detached;
            }
        }
        return counts;
    }
}
