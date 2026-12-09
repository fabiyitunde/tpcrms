using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Mixed;

// ── The reconstruction (MIX-003, MIX-030, MIX-R001, MIX-R002): one balance, every source on its own ──────────────

/// <summary>One repayment source on the loan: its own id and reference, what it asked for, was given, cut and posted.</summary>
public sealed record MixedRepaymentSourceDto(
    Guid ReservationId, string Source, string SourceKey, string? SourceReference, string? VerificationReference, decimal Requested, decimal Reserved,
    decimal Cut, string Status, int Sequence, string PriorityRule, int PriorityRuleVersion, string CapBasis, decimal OutstandingAtReserve,
    decimal ReservedBefore, DateTime ReservedAt, DateTime? ClosedAt, string? CloseReason, Guid? PostingInstructionId, string? PostingReference,
    string? PostingStage, string? CbsTransactionReference, decimal? Principal, decimal? Interest, decimal? Fees, decimal? Penalties, bool Reversed);

/// <summary>One excess, with its source and treatment.</summary>
public sealed record ExcessValueCaseDto(
    Guid Id, string Reference, string ExcessType, string? Source, string? SourceKey, string? SourceTransactionReference, decimal Amount, string Currency,
    string Status, string? Treatment, string? PolicyReference, string? ProposedBy, DateTime? ProposedAt, Guid? ApprovalRequestId, int? ApprovalVersion,
    DateTime? ApprovedAt, Guid? PostingInstructionId, DateTime DetectedAt, DateTime? ResolvedAt, string? ResolutionNote)
{
    public static ExcessValueCaseDto From(ExcessValueCase c) => new(c.Id, c.Reference, c.ExcessType.ToString(),
        c.SourceChannel is { } ch ? MixedRepaymentEvents.Source(ch) : null, c.SourceKey, c.SourceTransactionReference, c.Amount, c.Currency,
        c.Status.ToString(), c.Treatment?.ToString(), c.PolicyReference, c.ProposedBy, c.ProposedAt, c.ApprovalRequestId, c.ApprovalVersion,
        c.ApprovedAt, c.PostingInstructionId, c.DetectedAt, c.ResolvedAt, c.ResolutionNote);
}

/// <summary>
/// How much of a loan was settled by cash and by grain, what is pending, what is still owed and where every excess went
/// (CRMS-LR-011's acceptance condition). Confirmed figures are core banking's, from the CRMS's mirror of its transactions:
/// cash and grain postings the CRMS made, core banking's own nightly debit and teller postings, each net of reversals.
/// Pending reservations are shown apart and never taken off what is owed (MIX-R005). Nothing here is stored: it is worked
/// out the same way from the same records every time, so a replay gives the same answer (MIX-025).
/// </summary>
public sealed record MixedRepaymentSummaryDto(
    Guid FacilityId, string FacilityReference, string Currency, string FacilityStatus,
    bool CoreBankingAvailable, DateTime? AsOf, int? ProjectionVersion, decimal? Outstanding, decimal? OverpaidCredit, string ReconciliationStatus,
    decimal CashConfirmed, decimal GrainConfirmed, decimal AutomaticDebitConfirmed, decimal TellerConfirmed, decimal OtherConfirmed,
    decimal TotalConfirmed, decimal CashPending, decimal GrainPending, decimal ExcessHeld, decimal ExcessRefunded,
    bool SettlementReady, IReadOnlyList<string> SettlementBlockers, IReadOnlyList<MixedRepaymentSourceDto> Sources,
    IReadOnlyList<ExcessValueCaseDto> Excess);

public sealed record MixedRepaymentAuditDto(string EntityType, Guid EntityId, string Action, string? OldValue, string? NewValue, decimal? Amount,
    string Actor, DateTime At, string? CorrelationId, string? Note);

public class MixedRepaymentSummaryBuilder
{
    private readonly IRepaymentReservationRepository _repo;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFinancialPostingRepository _postings;
    private readonly IFacilitySettlementGate _gate;

    public MixedRepaymentSummaryBuilder(IRepaymentReservationRepository repo, ILoanServicingRepository servicing, IFinancialPostingRepository postings,
        IFacilitySettlementGate gate)
    {
        _repo = repo;
        _servicing = servicing;
        _postings = postings;
        _gate = gate;
    }

    public async Task<MixedRepaymentSummaryDto> BuildAsync(CreditFacility f, CancellationToken ct = default)
    {
        // Sequential on purpose: one DbContext.
        var reservations = await _repo.GetReservationsAsync(f.Id, ct);
        var cases = await _repo.GetExcessCasesAsync(f.Id, ct);
        var events = await _servicing.GetEventsAsync(f.Id, ct);
        var projection = await _servicing.GetLatestProjectionAsync(f.Id, ct);
        var postings = (await _postings.GetForFacilityAsync(f.Id, ct)).ToDictionary(i => i.Id);
        var byKey = postings.Values.ToDictionary(i => i.IdempotencyKey, StringComparer.Ordinal);
        var gate = await _gate.CheckAsync(f, ct);

        decimal cash = 0, grain = 0, debit = 0, teller = 0, other = 0;
        foreach (var e in events.Where(e => FineractLoanTransaction.IsPaymentType(e.CbsTypeId)))
        {
            // Each revision carries its own signed amount (a reversal is the negative of what it undoes), so the sum is net.
            var origin = events.FirstOrDefault(o => o.CbsTransactionId == e.CbsTransactionId && o.Revision == 0) ?? e;
            switch (SourceOf(origin, byKey))
            {
                case "CASH": cash += e.Amount; break;
                case "GRAIN": grain += e.Amount; break;
                case "STANDING_INSTRUCTION": debit += e.Amount; break;
                case "TELLER": teller += e.Amount; break;
                default: other += e.Amount; break;
            }
        }

        var notPosted = reservations.Where(r => r.IsActive).ToList();
        var sources = reservations.Select(r =>
        {
            var i = r.PostingInstructionId is { } pid && postings.TryGetValue(pid, out var p) ? p : null;
            return new MixedRepaymentSourceDto(r.Id, MixedRepaymentEvents.Source(r.Channel), r.SourceKey, r.SourceReference, r.VerificationReference,
                r.RequestedAmount, r.Amount, r.CutAmount, r.Status.ToString(), r.Sequence, r.PriorityRule, r.PriorityRuleVersion, r.CapBasis,
                r.OutstandingAtReserve, r.ReservedBeforeAtReserve, r.ReservedAt, r.ClosedAt, r.CloseReason, r.PostingInstructionId, i?.Reference,
                i?.LifecycleStage().ToString(), r.CbsTransactionReference, r.PrincipalPortion, r.InterestPortion, r.FeePortion, r.PenaltyPortion,
                r.ReversedAt is not null);
        }).ToList();

        var available = projection is { IsAvailable: true };
        var outstanding = available ? projection!.TotalOutstanding : null;
        var ready = gate.Blockers.Count == 0 && available && outstanding == 0 && (projection!.OverpaidCredit ?? 0) == 0
                    && projection.ReconciliationStatus == ServicingReconciliationStatus.Clean;
        var blockers = gate.Blockers.ToList();
        if (!available) blockers.Add("Core banking has not been read for the loan, or could not be.");
        else
        {
            if (outstanding > 0) blockers.Add($"Core banking says {outstanding:N2} is still owed.");
            if (projection!.OverpaidCredit > 0) blockers.Add($"Core banking holds {projection.OverpaidCredit:N2} overpaid; the refund comes first.");
            if (projection.ReconciliationStatus != ServicingReconciliationStatus.Clean) blockers.Add($"The loan's record is {projection.ReconciliationStatus}.");
        }

        return new MixedRepaymentSummaryDto(f.Id, f.FacilityReference, f.Currency, f.Status.ToString(), available, projection?.AsOf,
            projection?.ProjectionVersion, outstanding, available ? projection!.OverpaidCredit : null,
            projection?.ReconciliationStatus.ToString() ?? "NotRead",
            cash, grain, debit, teller, other, cash + grain + debit + teller + other,
            notPosted.Where(r => r.Channel == ReservationChannel.Cash).Sum(r => r.Amount),
            notPosted.Where(r => r.Channel == ReservationChannel.Grain).Sum(r => r.Amount),
            cases.Where(c => c.ExcessType != ExcessValueType.Overpayment && c.Treatment != ExcessTreatment.Refund).Sum(c => c.Amount),
            cases.Where(c => c.Treatment == ExcessTreatment.Refund && c.Status == ExcessCaseStatus.Resolved).Sum(c => c.Amount),
            ready, blockers, sources, cases.Select(ExcessValueCaseDto.From).ToList());
    }

    /// <summary>
    /// Where a confirmed repayment came from: a posting the CRMS made (cash or grain, by the instruction carrying its
    /// externalId), a grain offset by its payment type, core banking's nightly debit, or a teller.
    /// </summary>
    public static string SourceOf(LoanFinancialEvent e, IReadOnlyDictionary<string, FinancialPostingInstruction> byKey)
    {
        if (e.ExternalId is { } ext && byKey.TryGetValue(ext, out var i))
            return i.TransactionType == FinancialTransactionType.GrainOffset || i.Component == PostingComponent.Grain ? "GRAIN" : "CASH";
        return e.Channel switch
        {
            RepaymentChannel.GrainOffset => "GRAIN",
            RepaymentChannel.StandingInstruction => "STANDING_INSTRUCTION",
            RepaymentChannel.Teller => "TELLER",
            RepaymentChannel.Api => "CASH",
            _ => "OTHER",
        };
    }
}

// ── Staff ────────────────────────────────────────────────────────────────────────────────────

public sealed record GetMixedRepaymentSummaryQuery(Guid FacilityId, Guid UserId) : IRequest<ApplicationResult<MixedRepaymentSummaryDto>>;

public class GetMixedRepaymentSummaryHandler : IRequestHandler<GetMixedRepaymentSummaryQuery, ApplicationResult<MixedRepaymentSummaryDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly MixedRepaymentSummaryBuilder _builder;

    public GetMixedRepaymentSummaryHandler(ICreditFacilityRepository facilities, IRoleRepository roles, MixedRepaymentSummaryBuilder builder)
    {
        _facilities = facilities;
        _roles = roles;
        _builder = builder;
    }

    public async Task<ApplicationResult<MixedRepaymentSummaryDto>> Handle(GetMixedRepaymentSummaryQuery q, CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), MixedRepaymentPermissions.View))
            return ApplicationResult<MixedRepaymentSummaryDto>.Failure("You do not have access to mixed repayments.");
        var f = await _facilities.GetByIdAsync(q.FacilityId, ct);
        if (f is null) return ApplicationResult<MixedRepaymentSummaryDto>.Failure("There is no loan with that id.");
        return ApplicationResult<MixedRepaymentSummaryDto>.Success(await _builder.BuildAsync(f, ct));
    }
}

public sealed record GetMixedRepaymentAuditQuery(Guid FacilityId, Guid UserId) : IRequest<ApplicationResult<IReadOnlyList<MixedRepaymentAuditDto>>>;

public class GetMixedRepaymentAuditHandler : IRequestHandler<GetMixedRepaymentAuditQuery, ApplicationResult<IReadOnlyList<MixedRepaymentAuditDto>>>
{
    private readonly IRepaymentReservationRepository _repo;
    private readonly IRoleRepository _roles;

    public GetMixedRepaymentAuditHandler(IRepaymentReservationRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult<IReadOnlyList<MixedRepaymentAuditDto>>> Handle(GetMixedRepaymentAuditQuery q, CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), MixedRepaymentPermissions.View))
            return ApplicationResult<IReadOnlyList<MixedRepaymentAuditDto>>.Failure("You do not have access to mixed repayments.");
        var rows = await _repo.GetAuditAsync(q.FacilityId, ct);
        return ApplicationResult<IReadOnlyList<MixedRepaymentAuditDto>>.Success(rows.Select(a =>
            new MixedRepaymentAuditDto(a.EntityType, a.EntityId, a.Action, a.OldValue, a.NewValue, a.Amount, a.Actor, a.At, a.CorrelationId, a.Note)).ToList());
    }
}

public sealed record ProposeExcessTreatmentCommand(Guid CaseId, ExcessTreatment Treatment, string? Note, Guid UserId, string UserName)
    : IRequest<ApplicationResult<ExcessValueCaseDto>>;

public class ProposeExcessTreatmentHandler : IRequestHandler<ProposeExcessTreatmentCommand, ApplicationResult<ExcessValueCaseDto>>
{
    private readonly ExcessValueService _excess;

    public ProposeExcessTreatmentHandler(ExcessValueService excess) => _excess = excess;

    public async Task<ApplicationResult<ExcessValueCaseDto>> Handle(ProposeExcessTreatmentCommand c, CancellationToken ct = default)
    {
        var r = await _excess.ProposeAsync(c.CaseId, c.Treatment, c.Note, c.UserId, c.UserName, ct);
        return r.IsSuccess ? ApplicationResult<ExcessValueCaseDto>.Success(ExcessValueCaseDto.From(r.Value)) : ApplicationResult<ExcessValueCaseDto>.Failure(r.Error);
    }
}

public sealed record ExecuteExcessTreatmentCommand(Guid CaseId, Guid UserId, string UserName, string? CarriedOutReference = null)
    : IRequest<ApplicationResult<ExcessValueCaseDto>>;

public class ExecuteExcessTreatmentHandler : IRequestHandler<ExecuteExcessTreatmentCommand, ApplicationResult<ExcessValueCaseDto>>
{
    private readonly ExcessValueService _excess;
    private readonly FinancialPostingOrchestrator _orchestrator;

    public ExecuteExcessTreatmentHandler(ExcessValueService excess, FinancialPostingOrchestrator orchestrator)
    {
        _excess = excess;
        _orchestrator = orchestrator;
    }

    public async Task<ApplicationResult<ExcessValueCaseDto>> Handle(ExecuteExcessTreatmentCommand c, CancellationToken ct = default)
    {
        var r = string.IsNullOrWhiteSpace(c.CarriedOutReference)
            ? await _excess.ExecuteAsync(_orchestrator, c.CaseId, c.UserId, c.UserName, ct)
            : await _excess.RecordCarriedOutAsync(c.CaseId, c.CarriedOutReference, c.UserId, c.UserName, ct);
        return r.IsSuccess ? ApplicationResult<ExcessValueCaseDto>.Success(ExcessValueCaseDto.From(r.Value)) : ApplicationResult<ExcessValueCaseDto>.Failure(r.Error);
    }
}

/// <summary>Raises the FT-004 component for a reservation from its completed approval (MX-E).</summary>
public sealed record SubmitMixedComponentCommand(Guid ReservationId, Guid ApprovalRequestId, int ApprovalVersion, Guid UserId, string UserName,
    bool SendNow = false) : IRequest<ApplicationResult<PostingInstructionDto>>;

public class SubmitMixedComponentHandler : IRequestHandler<SubmitMixedComponentCommand, ApplicationResult<PostingInstructionDto>>
{
    private readonly MixedRepaymentCoordinator _coordinator;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly IRoleRepository _roles;

    public SubmitMixedComponentHandler(MixedRepaymentCoordinator coordinator, FinancialPostingOrchestrator orchestrator, IRoleRepository roles)
    {
        _coordinator = coordinator;
        _orchestrator = orchestrator;
        _roles = roles;
    }

    public async Task<ApplicationResult<PostingInstructionDto>> Handle(SubmitMixedComponentCommand c, CancellationToken ct = default)
    {
        if (!PostingPermissions.Has((await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name), PostingPermissions.Submit))
            return ApplicationResult<PostingInstructionDto>.Failure("You cannot raise postings.");
        var r = await _coordinator.SubmitComponentAsync(_orchestrator, c.ReservationId, c.ApprovalRequestId, c.ApprovalVersion, c.UserId, c.UserName, c.SendNow, ct);
        return r.IsSuccess ? ApplicationResult<PostingInstructionDto>.Success(PostingInstructionDto.From(r.Value)) : ApplicationResult<PostingInstructionDto>.Failure(r.Error);
    }
}

// ── The RH-SHF portal's read (MIX-024: only its own FAC's RH-SHF loan) ────────────────────────

public sealed record GetPortalMixedRepaymentQuery(PortalServicingRequest Request) : IRequest<PortalServicingResult<MixedRepaymentSummaryDto>>;

public class GetPortalMixedRepaymentHandler : IRequestHandler<GetPortalMixedRepaymentQuery, PortalServicingResult<MixedRepaymentSummaryDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly MixedRepaymentSummaryBuilder _builder;

    public GetPortalMixedRepaymentHandler(PortalFacilityResolver resolver, MixedRepaymentSummaryBuilder builder)
    {
        _resolver = resolver;
        _builder = builder;
    }

    public async Task<PortalServicingResult<MixedRepaymentSummaryDto>> Handle(GetPortalMixedRepaymentQuery q, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(q.Request, ct);
        if (f is null) return PortalServicingResult<MixedRepaymentSummaryDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnOrShadowAsync(FinancialSwitchNames.MixedRepaymentEnabled, f, ct))
            return PortalServicingResult<MixedRepaymentSummaryDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        var s = await _builder.BuildAsync(f, ct);
        // The portal sees no staff names or approval ids.
        return PortalServicingResult<MixedRepaymentSummaryDto>.Ok(s with
        {
            Excess = s.Excess.Select(x => x with { ProposedBy = null, ApprovalRequestId = null, ApprovalVersion = null }).ToList(),
        });
    }
}
