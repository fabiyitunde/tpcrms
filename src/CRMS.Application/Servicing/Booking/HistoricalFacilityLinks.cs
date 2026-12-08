using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Booking;

/// <summary>One loan core banking holds for the case's customer, and whether a CRMS facility already holds it.</summary>
public record CoreBankingLoanCandidate(long LoanId, string AccountNo, string ProductName, string Status, string? ExternalId,
    DateTime? DisbursedOn, bool InArrears, string? LinkedFacilityReference);

/// <summary>
/// Finds the loans core banking holds for a case's customer (CRMS-LR-003 FR-016): the customer is found by the
/// BOA account the case repays from, then every loan of that customer is listed. Read only; needs
/// HistoricalFacilityOnboardingEnabled on.
/// </summary>
public record SearchCoreBankingLoansForLinkQuery(FacilityTrack Track, Guid SourceId) : IRequest<ApplicationResult<List<CoreBankingLoanCandidate>>>;

public class SearchCoreBankingLoansForLinkHandler : IRequestHandler<SearchCoreBankingLoansForLinkQuery, ApplicationResult<List<CoreBankingLoanCandidate>>>
{
    private readonly IFacilityCaseOrigins _origins;
    private readonly IFineractDirectService _cbs;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;

    public SearchCoreBankingLoansForLinkHandler(IFacilityCaseOrigins origins, IFineractDirectService cbs, ICreditFacilityRepository facilities,
        IFinancialSwitches switches)
    {
        _origins = origins;
        _cbs = cbs;
        _facilities = facilities;
        _switches = switches;
    }

    public async Task<ApplicationResult<List<CoreBankingLoanCandidate>>> Handle(SearchCoreBankingLoansForLinkQuery request, CancellationToken ct = default)
    {
        static ApplicationResult<List<CoreBankingLoanCandidate>> Fail(string e) => ApplicationResult<List<CoreBankingLoanCandidate>>.Failure(e);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, FacilityBookingGate.ProgrammeOf(request.Track, null), null, ct))
            return Fail(HistoricalLinkSteps.Off);
        var account = await _origins.RepaymentAccountAsync(request.Track, request.SourceId, ct);
        if (string.IsNullOrWhiteSpace(account))
            return Fail("The case has no BOA account to find the customer in core banking by.");
        var client = await _cbs.GetNampBoaAccountAsync(account, ct);
        if (client.IsFailure)
            return Fail($"The customer could not be found in core banking: {client.Error}");
        var accounts = await _cbs.GetClientAccountsAsync(client.Value.ClientId, ct);
        if (accounts.IsFailure)
            return Fail($"The customer's loans could not be read from core banking: {accounts.Error}");

        var list = new List<CoreBankingLoanCandidate>();
        foreach (var l in accounts.Value.LoanAccounts)
        {
            var linked = await _facilities.GetByCbsLoanIdAsync(l.Id, ct);
            list.Add(new(l.Id, l.AccountNo, l.ProductName, l.Status, l.ExternalId, l.DisbursedOn, l.InArrears, linked?.FacilityReference));
        }
        return ApplicationResult<List<CoreBankingLoanCandidate>>.Success(list);
    }
}

public static class HistoricalLinkSteps
{
    public const string Off = "Historical facility onboarding is switched off (Admin > Financial Controls).";

    public static string Key(string facilityReference, long loanId) => $"LINK-{facilityReference}-{loanId}";

    /// <summary>
    /// Records a loan core banking already holds on the facility, as core banking holds it (FR-016; and the activation of a
    /// certified historical facility, CRMS-LR-015 H-ACT): its principal, what it disbursed and when, and its status. Nothing
    /// is written to core banking.
    /// </summary>
    public static Result Link(CreditFacility facility, long loanId, FineractLoanWithTransactions read, Guid userId, string userName, DateTime nowUtc)
    {
        var l = read.Loan;
        var disbursements = read.Transactions.Where(t => t.TypeId == FineractLoanTransaction.Disbursement && !t.ManuallyReversed).ToList();
        var status = l.StatusCode switch
        {
            >= 600 and < 700 => CreditFacilityStatus.Settled,
            700 => CreditFacilityStatus.Overpaid,
            300 => CreditFacilityStatus.Active,
            200 => CreditFacilityStatus.Booked,
            _ => disbursements.Count > 0 ? CreditFacilityStatus.Active : CreditFacilityStatus.BookingPending,
        };
        return facility.LinkExistingLoan(loanId, l.AccountNo, read.ClientId,
            l.ApprovedPrincipal > 0 ? l.ApprovedPrincipal : l.Principal, disbursements.Sum(t => t.Amount),
            disbursements.Count > 0 ? disbursements.Min(t => t.Date) : null, status, userId, userName, nowUtc);
    }
}

/// <summary>
/// Asks for a loan core banking already holds to be linked to a case's facility (CRMS-LR-003 FR-016, BI-11, BK-16).
/// The loan must be the case customer's and held by no other facility; the facility must hold no loan. A second
/// person approves the link through the approval engine (Financial Control checker); nothing is ever posted to
/// core banking for it, and the facility is never booked again afterwards.
/// </summary>
/// <param name="Cycle">RH-SHF: the cycle the loan belongs to (a Wet Season loan may be one the CRMS never booked).</param>
public record RequestHistoricalFacilityLinkCommand(FacilityTrack Track, Guid SourceId, int? Cycle, long CbsLoanId, string Reason,
    Guid UserId, string UserName) : IRequest<ApplicationResult<CreateApprovalRequestResult>>;

public class RequestHistoricalFacilityLinkHandler : IRequestHandler<RequestHistoricalFacilityLinkCommand, ApplicationResult<CreateApprovalRequestResult>>
{
    private readonly IFacilityCaseOrigins _origins;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFineractDirectService _cbs;
    private readonly CreateApprovalRequestHandler _createApproval;
    private readonly SubmitApprovalRequestHandler _submitApproval;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;

    public RequestHistoricalFacilityLinkHandler(IFacilityCaseOrigins origins, ICreditFacilityRepository facilities, IFineractDirectService cbs,
        CreateApprovalRequestHandler createApproval, SubmitApprovalRequestHandler submitApproval, IFinancialSwitches switches,
        IRoleRepository roles, IUnitOfWork uow)
    {
        _origins = origins;
        _facilities = facilities;
        _cbs = cbs;
        _createApproval = createApproval;
        _submitApproval = submitApproval;
        _switches = switches;
        _roles = roles;
        _uow = uow;
    }

    public async Task<ApplicationResult<CreateApprovalRequestResult>> Handle(RequestHistoricalFacilityLinkCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<CreateApprovalRequestResult> Fail(string e) => ApplicationResult<CreateApprovalRequestResult>.Failure(e);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, FacilityBookingGate.ProgrammeOf(request.Track, null), null, ct))
            return Fail(HistoricalLinkSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, BookingRoles.LinkMakerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer or Financial Control maker can ask for a loan to be linked.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Fail("Say why the loan belongs to this case; it is kept with the link.");

        if (await _facilities.GetByCbsLoanIdAsync(request.CbsLoanId, ct) is { } holder)
            return Fail($"Core banking loan {request.CbsLoanId} is already held by facility {holder.FacilityReference}.");

        var loan = await _cbs.GetLoanWithTransactionsAsync(request.CbsLoanId, ct);
        if (loan.IsFailure)
            return Fail($"Core banking loan {request.CbsLoanId} could not be read: {loan.Error}");
        var account = await _origins.RepaymentAccountAsync(request.Track, request.SourceId, ct);
        var client = string.IsNullOrWhiteSpace(account) ? null : await _cbs.GetNampBoaAccountAsync(account, ct);
        if (client is null || client.IsFailure || loan.Value.ClientId != client.Value.ClientId)
            return Fail("That loan does not belong to this case's customer in core banking. A loan is only linked to its own borrower.");

        var principal = loan.Value.Loan.ApprovedPrincipal > 0 ? loan.Value.Loan.ApprovedPrincipal : loan.Value.Loan.Principal;
        var origin = await _origins.BuildAsync(request.Track, request.SourceId, request.Cycle, ct: ct);
        if (origin.IsFailure)
            origin = await _origins.BuildAsync(request.Track, request.SourceId, request.Cycle, principal, ct);
        if (origin.IsFailure)
            return Fail(origin.Error);

        var facility = await _facilities.GetBySourceAsync(origin.Value.Track, origin.Value.SourceId, origin.Value.Cycle, ct);
        if (facility is not null && (facility.IsLive || facility.CbsLoanId is not null))
            return Fail($"Facility {facility.FacilityReference} already holds core banking loan {facility.CbsLoanAccountNumber ?? facility.CbsLoanId?.ToString()}. " +
                        "It is never linked to a second loan.");
        if (facility is null)
        {
            var created = CreditFacility.Create(origin.Value);
            if (created.IsFailure)
                return Fail(created.Error);
            facility = created.Value;
            await _facilities.AddAsync(facility, ct);
            await _uow.SaveChangesAsync(ct);
        }

        var raised = await _createApproval.Handle(new CreateApprovalRequestCommand(
            ApprovalActionType.HistoricalFacilityLink, facility.Id, null, decimal.Round(principal, 2),
            $"Link existing core banking loan {loan.Value.Loan.AccountNo} (id {request.CbsLoanId}) to {facility.FacilityReference}: {request.Reason.Trim()}",
            request.UserId, request.UserName, SourceTransactionId: request.CbsLoanId.ToString(), SubjectReference: "LINK",
            IdempotencyKey: HistoricalLinkSteps.Key(facility.FacilityReference, request.CbsLoanId)), ct);
        if (!raised.IsSuccess || raised.Data!.AlreadyExisted)
            return raised;
        var submitted = await _submitApproval.Handle(new SubmitApprovalRequestCommand(raised.Data.Id, request.UserId, request.UserName), ct);
        return submitted.IsSuccess ? raised : Fail(submitted.Error ?? "The link could not be sent for approval.");
    }
}

/// <summary>
/// The second person decides a link. Approved, the loan is read back from core banking again and the facility
/// records it as it stands there: no booking, no posting, no repost (FR-016). The approval is used once.
/// </summary>
public record DecideHistoricalFacilityLinkCommand(Guid ApprovalRequestId, bool Approve, string? Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityLinkResultDto>>;

public record FacilityLinkResultDto(Guid FacilityId, string FacilityReference, string Status, long? CbsLoanId, string? CbsLoanAccountNumber,
    decimal? BookedPrincipal, decimal? DrawnPrincipal);

public class DecideHistoricalFacilityLinkHandler : IRequestHandler<DecideHistoricalFacilityLinkCommand, ApplicationResult<FacilityLinkResultDto>>
{
    private readonly IApprovalRepository _approvals;
    private readonly DecideApprovalHandler _decide;
    private readonly IApprovalGate _gate;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;

    public DecideHistoricalFacilityLinkHandler(IApprovalRepository approvals, DecideApprovalHandler decide, IApprovalGate gate,
        ICreditFacilityRepository facilities, IFineractDirectService cbs, IFinancialSwitches switches, IUnitOfWork uow)
    {
        _approvals = approvals;
        _decide = decide;
        _gate = gate;
        _facilities = facilities;
        _cbs = cbs;
        _switches = switches;
        _uow = uow;
    }

    public async Task<ApplicationResult<FacilityLinkResultDto>> Handle(DecideHistoricalFacilityLinkCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityLinkResultDto> Fail(string e) => ApplicationResult<FacilityLinkResultDto>.Failure(e);
        var approval = await _approvals.ReadRequestAsync(request.ApprovalRequestId, ct);
        if (approval is null || approval.ActionType != ApprovalActionType.HistoricalFacilityLink)
            return Fail("Link request not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, approval.Programme, null, ct))
            return Fail(HistoricalLinkSteps.Off);
        if (approval.CurrentStage is not { } stage)
            return Fail("The link request is not waiting for a decision.");
        if (!long.TryParse(approval.SourceTransactionId, out var loanId))
            return Fail("The link request does not name a core banking loan.");

        var outcome = request.Approve
            ? ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Recommend : ApprovalDecisionOutcome.Approve
            : ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Return : ApprovalDecisionOutcome.Reject;
        var decided = await _decide.Handle(new DecideApprovalCommand(approval.Id, stage, outcome, approval.Version, request.Reason,
            request.UserId, request.UserName), ct);
        if (!decided.IsSuccess)
            return Fail(decided.Error ?? "The decision could not be recorded.");

        var facility = await _facilities.GetByIdAsync(approval.FacilityId, ct);
        if (facility is null)
            return Fail("The facility cannot be found.");
        var after = await _approvals.ReadRequestAsync(approval.Id, ct);
        if (after?.Status != ApprovalRequestStatus.Approved)
            return ApplicationResult<FacilityLinkResultDto>.Success(Dto(facility));

        var verified = await _gate.VerifyAsync(after.Id, after.Version, after.Amount, facility.Id, ApprovalActionType.HistoricalFacilityLink, ct);
        if (!verified.IsEligible)
            return Fail("The link approval does not hold: " + string.Join(" ", verified.Problems));
        if (await _facilities.GetByCbsLoanIdAsync(loanId, ct) is { } holder && holder.Id != facility.Id)
            return Fail($"Core banking loan {loanId} was linked to facility {holder.FacilityReference} meanwhile.");

        // Core banking's figures as they stand now; nothing is written there.
        var loan = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (loan.IsFailure)
            return Fail($"Core banking loan {loanId} could not be read back: {loan.Error}. The link is approved and can be completed by deciding again later.");
        var linked = HistoricalLinkSteps.Link(facility, loanId, loan.Value, request.UserId, request.UserName, DateTime.UtcNow);
        if (linked.IsFailure)
            return Fail(linked.Error);
        var claimed = await _gate.ClaimExecutionAsync(after.Id, after.Version, HistoricalLinkSteps.Key(facility.FacilityReference, loanId), ct);
        if (claimed.IsFailure)
            return Fail(claimed.Error);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<FacilityLinkResultDto>.Success(Dto(facility));
    }

    private static FacilityLinkResultDto Dto(CreditFacility f) =>
        new(f.Id, f.FacilityReference, f.Status.ToString(), f.CbsLoanId, f.CbsLoanAccountNumber, f.BookedPrincipal, f.DrawnPrincipal);
}
