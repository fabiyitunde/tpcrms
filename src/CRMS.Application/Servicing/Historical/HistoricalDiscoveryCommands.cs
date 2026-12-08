using System.Globalization;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Historical;

// Steps 1 and 2 of CRMS-LR-015 H-FLOW: identify the FAC, season and borrower, and discover the facility in core banking and
// the CRMS. Discovery reads core banking and writes only the CRMS's own onboarding records; it never books, posts or links.

/// <summary>
/// Finds the loans core banking holds for a case's customer that no CRMS facility booked, and opens one onboarding for each
/// (H-FLOW steps 1-2, HFC-001 to HFC-005). The customer is found by the BOA account the case repays from, never by name, phone
/// or narration (H-ID). One loan: it is the case's. None: credit was approved without a booking (HFC-002), kept as history
/// with no opening balance. More than one: each is held as a duplicate (HFC-005, HIST-003) until an officer assigns the right
/// one to the case. Running it again finds the same onboardings (restart safe, HIST-027).
/// </summary>
public record DiscoverHistoricalFacilitiesCommand(FacilityTrack Track, Guid SourceId, int? Cycle, Guid UserId, string UserName)
    : IRequest<ApplicationResult<List<HistoricalOnboardingSummaryDto>>>;

public class DiscoverHistoricalFacilitiesHandler : IRequestHandler<DiscoverHistoricalFacilitiesCommand, ApplicationResult<List<HistoricalOnboardingSummaryDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IFacilityCaseOrigins _origins;
    private readonly IFineractDirectService _cbs;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;

    public DiscoverHistoricalFacilitiesHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IFacilityCaseOrigins origins,
        IFineractDirectService cbs, ICreditFacilityRepository facilities, IFinancialSwitches switches, IRoleRepository roles)
    {
        _repo = repo;
        _svc = svc;
        _origins = origins;
        _cbs = cbs;
        _facilities = facilities;
        _switches = switches;
        _roles = roles;
    }

    public async Task<ApplicationResult<List<HistoricalOnboardingSummaryDto>>> Handle(DiscoverHistoricalFacilitiesCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<List<HistoricalOnboardingSummaryDto>> Fail(string e) => ApplicationResult<List<HistoricalOnboardingSummaryDto>>.Failure(e);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, FacilityBookingGate.ProgrammeOf(c.Track, null), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can onboard a historical facility.");

        var origin = await HistoricalCase.OriginAsync(_origins, c.Track, c.SourceId, c.Cycle, ct);
        if (origin.IsFailure)
            return Fail(origin.Error);
        var o = origin.Value;
        var account = await _origins.RepaymentAccountAsync(c.Track, c.SourceId, ct);
        if (string.IsNullOrWhiteSpace(account))
            return Fail("The case has no BOA account to find the customer in core banking by. A loan is never matched by name or phone.");
        var client = await _cbs.GetNampBoaAccountAsync(account, ct);
        if (client.IsFailure)
            return Fail($"The customer could not be found in core banking: {client.Error}. Nothing was recorded.");
        var accounts = await _cbs.GetClientAccountsAsync(client.Value.ClientId, ct);
        if (accounts.IsFailure)
            return Fail($"The customer's loans could not be read from core banking: {accounts.Error}. Nothing was recorded.");

        var now = _svc.Now;
        var results = new List<HistoricalFacilityOnboarding>();
        var forCase = await _repo.GetByCaseAsync(c.SourceId, o.Cycle, ct);
        var candidates = new List<(ClientLoanAccountSummary Loan, CreditFacility? Holder)>();
        // Disbursed loans only (active, closed or overpaid): one never disbursed owes nothing (LR-003 BD-01).
        foreach (var l in accounts.Value.LoanAccounts.Where(l => l.StatusCode >= ServicingReconciliationRules.CbsActive).OrderBy(l => l.Id))
        {
            if (await _repo.GetByCbsLoanIdAsync(l.Id, ct) is { } existing)
            {
                results.Add(existing);
                continue;
            }
            var holder = await _facilities.GetByCbsLoanIdAsync(l.Id, ct);
            var sameCase = holder is not null && holder.Track == c.Track && holder.SourceId == c.SourceId && holder.Cycle == o.Cycle;
            // A loan the CRMS booked is not historical; one another case holds is not this case's.
            if (holder is not null && (!sameCase || holder.OpeningBalanceStatus is null))
                continue;
            candidates.Add((l, holder));
        }

        var added = new List<HistoricalFacilityOnboarding>();
        if (candidates.Count == 0 && results.Count == 0 && forCase is null)
        {
            var none = HistoricalFacilityOnboarding.Discover(HistoricalSources.Crms, c.Track, c.SourceId, o.Cycle, o.SourceReference, o.OfferId,
                o.BorrowerPartyId, o.BorrowerPartyName, o.Programme, o.Season, client.Value.ClientId, null, null, o.Currency,
                HistoricalClassification.CreditApprovedNoBooking, HistoricalOnboardingStatus.HistoryOnly,
                "Credit was approved but core banking holds no disbursed loan for the customer: no loan, no opening balance (HFC-002).",
                c.UserName, now);
            added.Add(none);
        }
        else if (candidates.Count == 1 && forCase is null && results.All(r => r.SourceId != c.SourceId))
        {
            var (l, holder) = candidates[0];
            var one = HistoricalFacilityOnboarding.Discover(HistoricalSources.CoreBanking, c.Track, c.SourceId, o.Cycle, o.SourceReference, o.OfferId,
                o.BorrowerPartyId, o.BorrowerPartyName, o.Programme, o.Season, client.Value.ClientId, l.Id, l.AccountNo, o.Currency,
                l.StatusCode is >= 600 and < 700 ? HistoricalClassification.FullySettled : HistoricalClassification.BookedInCoreBanking,
                string.IsNullOrWhiteSpace(o.BorrowerPartyId) ? HistoricalOnboardingStatus.Blocked : HistoricalOnboardingStatus.Discovered,
                string.IsNullOrWhiteSpace(o.BorrowerPartyId) ? "The case names no FAC id; the borrower cannot be identified." : null,
                c.UserName, now);
            if (holder is not null)
                one.UseFacility(holder.Id, holder.FacilityReference, now);
            added.Add(one);
        }
        else
        {
            // More than one loan, or a loan beside one already onboarded for the case: none is taken for the case by guesswork.
            foreach (var (l, _) in candidates)
                added.Add(HistoricalFacilityOnboarding.Discover(HistoricalSources.CoreBanking, c.Track, null, o.Cycle, o.SourceReference, o.OfferId,
                    o.BorrowerPartyId, o.BorrowerPartyName, o.Programme, o.Season, client.Value.ClientId, l.Id, l.AccountNo, o.Currency,
                    HistoricalClassification.DuplicateOrConflicting, HistoricalOnboardingStatus.Blocked,
                    $"Core banking holds more than one loan for case {o.SourceReference}'s customer. An officer must assign the right one (HFC-005).",
                    c.UserName, now));
        }

        foreach (var a in added)
        {
            await _repo.AddAsync(a, ct);
            await _svc.AuditAsync(a, "Discovered", $"{a.Classification}: {a.StatusReason ?? "found in core banking."} Loan {a.CbsLoanAccountNumber ?? "none"}.",
                c.UserId, c.UserName, ct);
            var findings = new List<HistoricalFinding>();
            if (a.Classification == HistoricalClassification.DuplicateOrConflicting)
                findings.Add(new(ServicingExceptionType.HistoricalDuplicateFacility, "case", $"one loan for {o.SourceReference}",
                    $"{candidates.Count + (forCase is null ? 0 : 1)} loans", a.StatusReason ?? ""));
            if (string.IsNullOrWhiteSpace(a.FacId) || a.SourceId is null && a.Classification != HistoricalClassification.DuplicateOrConflicting)
                findings.Add(new(ServicingExceptionType.HistoricalMissingBorrowerMapping, "borrower", "a CRMS case and FAC id", "none",
                    "The loan is tied to no CRMS case or FAC id; it cannot be certified until an officer assigns it."));
            if (findings.Count > 0)
                await _svc.SyncExceptionsAsync(a, findings, _ => false, ct);
        }
        if (added.Count > 0 && !await _repo.TrySaveAsync(ct))
        {
            // Another discovery of the same case got there first (the loan and the case are unique): read what it recorded.
            _svc.ForgetPending();
            results.Clear();
            results.AddRange(await _repo.GetBySourceAsync(c.SourceId, ct));
            foreach (var (l, _) in candidates)
                if (await _repo.GetByCbsLoanIdAsync(l.Id, ct) is { } won && results.All(r => r.Id != won.Id))
                    results.Add(won);
            return ApplicationResult<List<HistoricalOnboardingSummaryDto>>.Success(results.Select(HistoricalOnboardingSummaryDto.From).ToList());
        }

        results.AddRange(added);
        if (forCase is not null && results.All(r => r.Id != forCase.Id))
            results.Insert(0, forCase);
        return ApplicationResult<List<HistoricalOnboardingSummaryDto>>.Success(results.Select(HistoricalOnboardingSummaryDto.From).ToList());
    }
}

/// <summary>
/// Opens an onboarding for one loan core banking holds when no CRMS case is known for it yet (H-FLOW step 2). It is Blocked
/// with a missing borrower mapping (HIST-004) until an officer assigns its case: it is never tied to a borrower by name.
/// </summary>
public record DiscoverHistoricalLoanCommand(long CbsLoanId, Guid UserId, string UserName) : IRequest<ApplicationResult<HistoricalOnboardingSummaryDto>>;

public class DiscoverHistoricalLoanHandler : IRequestHandler<DiscoverHistoricalLoanCommand, ApplicationResult<HistoricalOnboardingSummaryDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IFineractDirectService _cbs;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;

    public DiscoverHistoricalLoanHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IFineractDirectService cbs,
        ICreditFacilityRepository facilities, IFinancialSwitches switches, IRoleRepository roles)
    {
        _repo = repo;
        _svc = svc;
        _cbs = cbs;
        _facilities = facilities;
        _switches = switches;
        _roles = roles;
    }

    public async Task<ApplicationResult<HistoricalOnboardingSummaryDto>> Handle(DiscoverHistoricalLoanCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<HistoricalOnboardingSummaryDto> Fail(string e) => ApplicationResult<HistoricalOnboardingSummaryDto>.Failure(e);
        if (!await _switches.SwitchedOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can onboard a historical facility.");
        if (await _repo.GetByCbsLoanIdAsync(c.CbsLoanId, ct) is { } existing)
            return ApplicationResult<HistoricalOnboardingSummaryDto>.Success(HistoricalOnboardingSummaryDto.From(existing));
        if (await _facilities.GetByCbsLoanIdAsync(c.CbsLoanId, ct) is { OpeningBalanceStatus: null } booked)
            return Fail($"Core banking loan {c.CbsLoanId} is facility {booked.FacilityReference}, booked through the CRMS. It is not historical.");

        var read = await _cbs.GetLoanWithTransactionsAsync(c.CbsLoanId, ct);
        if (read.IsFailure)
            return Fail($"Core banking loan {c.CbsLoanId} could not be read: {read.Error}. Nothing was recorded.");
        var l = read.Value;
        var o = HistoricalFacilityOnboarding.Discover(HistoricalSources.CoreBanking, FacilityTrack.Rhshf, null, 1, null, null, null, null, null, null,
            l.ClientId, c.CbsLoanId, l.Loan.AccountNo, l.CurrencyCode ?? "NGN",
            l.Loan.StatusCode is >= 600 and < 700 ? HistoricalClassification.FullySettled : HistoricalClassification.BookedInCoreBanking,
            HistoricalOnboardingStatus.Blocked, "No CRMS case or FAC is known for this loan. An officer must assign its case (HIST-004).", c.UserName, _svc.Now);
        await _repo.AddAsync(o, ct);
        await _svc.AuditAsync(o, "Discovered", $"Core banking loan {l.Loan.AccountNo} found with no CRMS case: blocked until its borrower is identified.",
            c.UserId, c.UserName, ct);
        await _svc.SyncExceptionsAsync(o, [new(ServicingExceptionType.HistoricalMissingBorrowerMapping, "borrower", "a CRMS case and FAC id", "none",
            "The loan is tied to no CRMS case or FAC id. It is never matched by name, phone or narration; an officer must assign its case.")], _ => false, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            var won = await _repo.GetByCbsLoanIdAsync(c.CbsLoanId, ct);
            return won is null ? Fail("The loan could not be recorded. Try again.") : ApplicationResult<HistoricalOnboardingSummaryDto>.Success(HistoricalOnboardingSummaryDto.From(won));
        }
        return ApplicationResult<HistoricalOnboardingSummaryDto>.Success(HistoricalOnboardingSummaryDto.From(o));
    }
}

/// <summary>
/// Ties a discovered loan to its CRMS case (H-ID, HIST-004, HFC-005): the loan must belong to the case customer's core banking
/// client, found by the case's BOA account (never by name), and no other loan may already be onboarded for the case and cycle
/// (the database holds the case unique). Settles a blocked or duplicate onboarding so it can be reconstructed.
/// </summary>
public record AssignHistoricalLoanToCaseCommand(Guid OnboardingId, FacilityTrack Track, Guid SourceId, int? Cycle, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<HistoricalOnboardingSummaryDto>>;

public class AssignHistoricalLoanToCaseHandler : IRequestHandler<AssignHistoricalLoanToCaseCommand, ApplicationResult<HistoricalOnboardingSummaryDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IFacilityCaseOrigins _origins;
    private readonly IFineractDirectService _cbs;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;

    public AssignHistoricalLoanToCaseHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IFacilityCaseOrigins origins,
        IFineractDirectService cbs, ICreditFacilityRepository facilities, IFinancialSwitches switches, IRoleRepository roles)
    {
        _repo = repo;
        _svc = svc;
        _origins = origins;
        _cbs = cbs;
        _facilities = facilities;
        _switches = switches;
        _roles = roles;
    }

    public async Task<ApplicationResult<HistoricalOnboardingSummaryDto>> Handle(AssignHistoricalLoanToCaseCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<HistoricalOnboardingSummaryDto> Fail(string e) => ApplicationResult<HistoricalOnboardingSummaryDto>.Failure(e);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, FacilityBookingGate.ProgrammeOf(c.Track, null), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can assign a historical loan.");
        if (string.IsNullOrWhiteSpace(c.Reason))
            return Fail("Say why the loan is this case's; it is kept in the audit.");
        var o = await _repo.GetAsync(c.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (o.Status is not (HistoricalOnboardingStatus.Blocked or HistoricalOnboardingStatus.Discovered or HistoricalOnboardingStatus.Held))
            return Fail($"An onboarding that is {o.Status} cannot be given another case.");
        if (o.CbsLoanId is not { } loanId)
            return Fail("This onboarding has no core banking loan to assign.");

        var origin = await HistoricalCase.OriginAsync(_origins, c.Track, c.SourceId, c.Cycle, ct);
        if (origin.IsFailure)
            return Fail(origin.Error);
        var account = await _origins.RepaymentAccountAsync(c.Track, c.SourceId, ct);
        var client = string.IsNullOrWhiteSpace(account) ? null : await _cbs.GetNampBoaAccountAsync(account, ct);
        var loan = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (loan.IsFailure)
            return Fail($"Core banking loan {loanId} could not be read: {loan.Error}.");
        if (client is null || client.IsFailure || loan.Value.ClientId != client.Value.ClientId)
            return Fail("That loan does not belong to this case's customer in core banking. A loan is only tied to its own borrower, never by name.");
        if (string.IsNullOrWhiteSpace(origin.Value.BorrowerPartyId))
            return Fail("The case names no FAC id, so the borrower cannot be identified.");
        if (await _repo.GetByCaseAsync(c.SourceId, origin.Value.Cycle, ct) is { } other && other.Id != o.Id)
            return Fail($"Onboarding {other.Reference} is already this case's for cycle {origin.Value.Cycle}. A case and cycle has one loan.");
        if (await _facilities.GetBySourceAsync(c.Track, c.SourceId, origin.Value.Cycle, ct) is { CbsLoanId: { } held } f && held != loanId)
            return Fail($"Facility {f.FacilityReference} already holds core banking loan {held}.");

        var v = origin.Value;
        var now = _svc.Now;
        o.SetBorrower(c.Track, c.SourceId, v.Cycle, v.SourceReference, v.OfferId, v.BorrowerPartyId, v.BorrowerPartyName, v.Programme, v.Season, now);
        o.Reclassify(loan.Value.Loan.StatusCode is >= 600 and < 700 ? HistoricalClassification.FullySettled : HistoricalClassification.BookedInCoreBanking,
            HistoricalOnboardingStatus.Discovered, null, now);
        if (await _facilities.GetBySourceAsync(c.Track, c.SourceId, v.Cycle, ct) is { } facility)
            o.UseFacility(facility.Id, facility.FacilityReference, now);
        await _svc.AuditAsync(o, "CaseAssigned", $"Loan {o.CbsLoanAccountNumber} assigned to case {v.SourceReference} cycle {v.Cycle} (FAC {v.BorrowerPartyId}): {c.Reason.Trim()}",
            c.UserId, c.UserName, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            return Fail("Another loan was assigned to that case a moment ago, or the onboarding changed. Reload it.");
        }
        return ApplicationResult<HistoricalOnboardingSummaryDto>.Success(HistoricalOnboardingSummaryDto.From(o));
    }
}

/// <summary>A case's identity for onboarding: the case's own facility origin, or, when the case has no approved amount (credit
/// approved long ago, or never ratified here), the same identity with a stand-in amount that is never used as a figure.</summary>
internal static class HistoricalCase
{
    public static async Task<Domain.Common.Result<CreditFacilityOrigin>> OriginAsync(IFacilityCaseOrigins origins, FacilityTrack track, Guid sourceId,
        int? cycle, CancellationToken ct)
    {
        var origin = await origins.BuildAsync(track, sourceId, cycle, ct: ct);
        if (origin.IsSuccess)
            return origin;
        var identity = await origins.BuildAsync(track, sourceId, cycle, 1m, ct);
        return identity.IsSuccess ? identity : origin;
    }

    public static string Id(long v) => v.ToString(CultureInfo.InvariantCulture);
}
