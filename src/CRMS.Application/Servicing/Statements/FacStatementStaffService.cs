using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Statements;

/// <summary>
/// The staff view of the FAC dashboard and statements (CRMS-LR-016 "staff views of the same"): on the Repayments tab of
/// any booked facility, the same summary, balance, opening position and pending items the FAC sees, the statements and
/// schedule documents produced for it, and the log of every access. Staff produce statements and documents the same way
/// the portal does, logged under their user id.
/// </summary>
public class FacStatementStaffService
{
    private readonly FacLoanFeedService _feed;
    private readonly FacStatementService _documents;
    private readonly IFacStatementRepository _statements;
    private readonly ICreditFacilityRepository _facilities;

    public FacStatementStaffService(FacLoanFeedService feed, FacStatementService documents, IFacStatementRepository statements,
        ICreditFacilityRepository facilities)
    {
        _feed = feed;
        _documents = documents;
        _statements = statements;
        _facilities = facilities;
    }

    public async Task<FacStatementsPanelDto?> GetPanelAsync(Guid facilityId, CancellationToken ct = default)
    {
        var f = await _facilities.GetByIdAsync(facilityId, ct);
        if (f is null) return null;
        if (f.CbsLoanId is null || !await _feed.EnabledForAsync(f, ct))
            return new FacStatementsPanelDto(false, null, null, [], []);
        var summary = await _feed.SummaryOfAsync(f, ct);
        var pending = await _feed.PendingOfAsync(f, ct);
        var docs = (await _statements.GetForFacilityAsync(f.Id, 50, ct)).Select(s => new FacStatementRecordDto(s.Id, s.Reference, s.Kind.ToString(),
            s.Outcome.ToString(), s.WithheldCode, s.PeriodFrom, s.PeriodTo, s.ReconciliationStatus, s.ProjectionVersion, s.OpeningTotal, s.ClosingTotal,
            s.LineCount, s.Audience.ToString(), s.RequestedByName, s.GeneratedAt, s.ContentHash)).ToList();
        var access = (await _statements.GetAccessForFacilityAsync(f.Id, 100, ct)).Select(a => new FacDocumentAccessDto(a.At, a.Audience.ToString(),
            a.ActorId, a.ActorName, a.StatementReference, a.Kind?.ToString(), a.Format.ToString(), a.Action, a.Outcome.ToString(), a.Reason, a.ByteCount)).ToList();
        return new FacStatementsPanelDto(true, summary, pending, docs, access);
    }

    public async Task<PortalServicingResult<FacStatementDto>> IssueStatementAsync(Guid facilityId, DateOnly from, DateOnly to, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var f = await EnabledFacilityAsync(facilityId, ct);
        if (f is null) return PortalServicingResult<FacStatementDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        return await _documents.IssueStatementAsync(f, from, to, Staff(userId, userName), null, ct);
    }

    public async Task<PortalServicingResult<FacScheduleDocumentDto>> IssueScheduleAsync(Guid facilityId, Guid userId, string userName, CancellationToken ct = default)
    {
        var f = await EnabledFacilityAsync(facilityId, ct);
        if (f is null) return PortalServicingResult<FacScheduleDocumentDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        return await _documents.IssueScheduleAsync(f, Staff(userId, userName), null, ct);
    }

    /// <summary>A recorded statement read again from its snapshot, for staff.</summary>
    public async Task<FacStatementDto?> ReplayAsync(string reference, Guid userId, string userName, CancellationToken ct = default)
    {
        var s = await _statements.GetByReferenceAsync(reference, ct);
        if (s is null || s.Kind != FacDocumentKind.Statement) return null;
        var f = await _facilities.GetByIdAsync(s.FacilityId, ct);
        return f is null ? null : await _documents.ReplayStatementAsync(s, f, Staff(userId, userName), ct: ct);
    }

    /// <summary>The file of a recorded document for a staff download (the signed intranet link), logged under the user.</summary>
    public async Task<PortalServicingResult<FacDocumentFile>> FileAsync(string reference, FacDocumentFormat format, Guid userId, CancellationToken ct = default)
    {
        var actor = Staff(userId, null);
        var s = await _statements.GetByReferenceAsync(reference, ct);
        var f = s is null ? null : await _facilities.GetByIdAsync(s.FacilityId, ct);
        if (s is null || f is null)
        {
            await _documents.DenyAsync(actor, null, null, null, null, format, FacStatementService.ActionDownload, $"{FacStatementService.StatementNotFound} ({reference})", ct);
            return PortalServicingResult<FacDocumentFile>.No(PortalServicingRefusal.NotFound, FacStatementService.StatementNotFound);
        }
        return await _documents.RenderAsync(s, f, format, actor, ct);
    }

    private async Task<CreditFacility?> EnabledFacilityAsync(Guid facilityId, CancellationToken ct)
    {
        var f = await _facilities.GetByIdAsync(facilityId, ct);
        return f is { CbsLoanId: not null } && await _feed.EnabledForAsync(f, ct) ? f : null;
    }

    private static FacDocumentActor Staff(Guid userId, string? userName) => new(FacStatementAudience.Staff, userId.ToString(), userName);
}
