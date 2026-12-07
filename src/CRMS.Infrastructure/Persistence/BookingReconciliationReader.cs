using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// The booking reconciliation dashboard's ten views (CRMS-LR-003 FR-017), read straight from the database with no
/// tracking. Each query is bounded by <c>take</c>; they run one after another on the one context.
/// </summary>
public class BookingReconciliationReader : IBookingReconciliationReader
{
    private static readonly ServicingExceptionType[] ProgrammeTypes =
    [
        ServicingExceptionType.FacilityBorrowerMismatch, ServicingExceptionType.FacilityProgrammeMismatch,
        ServicingExceptionType.FacilitySeasonMismatch, ServicingExceptionType.FacilityEopMismatch,
        ServicingExceptionType.FacilityAmountMismatch, ServicingExceptionType.FacilityOfferVersionMismatch,
        ServicingExceptionType.BookedPrincipalMismatch, ServicingExceptionType.DrawnPrincipalMismatch,
    ];

    private readonly CRMSDbContext _db;

    public BookingReconciliationReader(CRMSDbContext db) => _db = db;

    /// <summary>When core banking began holding a pending booking for its own checker: the first of the latest unbroken run
    /// of attempts it answered that way. Null when the last attempt was not held.</summary>
    internal static DateTime? HeldSince(CreditFacility f)
    {
        DateTime? since = null;
        foreach (var a in f.Attempts.OrderByDescending(a => a.AttemptNumber))
        {
            if (a.Outcome != FacilityBookingOutcome.AwaitingCoreBankingApproval) break;
            since = a.AttemptedAt;
        }
        return since;
    }

    public async Task<BookingReconciliationDashboard> ReadAsync(int take, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var facilities = await _db.CreditFacilities.AsNoTracking().Include(f => f.Attempts).Include(f => f.Drawdowns).AsSplitQuery()
            .Where(f => f.Status != CreditFacilityStatus.Settled && f.Status != CreditFacilityStatus.Cancelled)
            .OrderByDescending(f => f.UpdatedAt).Take(take * 4).ToListAsync(ct);
        var openRequests = await _db.FacilityBookingRequests.AsNoTracking()
            .Where(r => r.OpenSlot != null).OrderByDescending(r => r.RequestedAt).Take(take * 2).ToListAsync(ct);
        var openBySource = openRequests.Select(r => (r.Track, r.SourceId, r.Cycle)).ToHashSet();

        // 1. Approved offers awaiting booking: at the booking stage, no live facility, no open request.
        var awaitingOffers = new List<BookingDashboardRow>();
        var liveSources = await _db.CreditFacilities.AsNoTracking()
            .Where(f => f.Status == CreditFacilityStatus.Active || f.Status == CreditFacilityStatus.Booked || f.Status == CreditFacilityStatus.Settled
                        || f.Status == CreditFacilityStatus.Overpaid || f.Status == CreditFacilityStatus.Cancelled)
            .Select(f => new { f.Track, f.SourceId, f.Cycle }).ToListAsync(ct);
        var live = liveSources.Select(x => (x.Track, x.SourceId, x.Cycle)).ToHashSet();

        var rhshf = await _db.RhshfCreditProfiles.AsNoTracking()
            .Where(p => p.Status == RhshfCaseStatus.UnderReview && p.InternalStage == RhshfInternalStage.Disbursement)
            .OrderBy(p => p.UpdatedAt).Take(take)
            .Select(p => new { p.Id, p.Reference, p.CompanyName, p.ProgrammeCode, p.ApprovedAmount, p.Currency, p.CurrentCycleNumber, p.UpdatedAt })
            .ToListAsync(ct);
        foreach (var p in rhshf.Where(p => !live.Contains((FacilityTrack.Rhshf, p.Id, p.CurrentCycleNumber))
                                           && !openBySource.Contains((FacilityTrack.Rhshf, p.Id, p.CurrentCycleNumber))))
            awaitingOffers.Add(new(FacilityTrack.Rhshf, null, $"{p.Reference}-C{p.CurrentCycleNumber}", p.CompanyName, p.ProgrammeCode,
                string.IsNullOrWhiteSpace(p.Currency) ? "NGN" : p.Currency, p.ApprovedAmount, "Awaiting booking", BookingDashboardText.Crms,
                BookingDashboardText.BookingOfficer, "The offer is accepted and the case is at the booking stage; nothing is booked yet.",
                "Raise a booking request (or book from the case while booking requests are off).", p.UpdatedAt, SourceId: p.Id));

        var namp = await _db.NampApplications.AsNoTracking()
            .Where(a => a.Status == NampApplicationStatus.Deployment && a.FineractDisbursedOn == null)
            .Take(take).Select(a => new { a.Id, a.ApplicationNumber, a.ApplicantName, a.CompanyName, a.LoanAmount, a.OfferAcceptedAt }).ToListAsync(ct);
        foreach (var a in namp.Where(a => !live.Contains((FacilityTrack.Namp, a.Id, 1)) && !openBySource.Contains((FacilityTrack.Namp, a.Id, 1))))
            awaitingOffers.Add(new(FacilityTrack.Namp, null, a.ApplicationNumber, a.CompanyName ?? a.ApplicantName, "NAMP", "NGN", a.LoanAmount,
                "Awaiting deployment booking", BookingDashboardText.Crms, BookingDashboardText.BookingOfficer,
                "Pre-deployment is complete and the application is at deployment; nothing is booked yet.",
                "Raise a booking request (or confirm deployment while booking requests are off).", a.OfferAcceptedAt, SourceId: a.Id));

        var corporate = await _db.LoanApplications.AsNoTracking()
            .Where(a => a.Status == LoanApplicationStatus.Disbursement && a.DisbursedAt == null)
            .Take(take).ToListAsync(ct);
        foreach (var a in corporate.Where(a => !live.Contains((FacilityTrack.Corporate, a.Id, 1)) && !openBySource.Contains((FacilityTrack.Corporate, a.Id, 1))))
            awaitingOffers.Add(new(FacilityTrack.Corporate, null, a.ApplicationNumber, a.CustomerName, null, a.ApprovedAmount?.Currency ?? "NGN",
                a.ApprovedAmount?.Amount, "Awaiting booking", BookingDashboardText.Crms, BookingDashboardText.BookingOfficer,
                "The application is at disbursement; nothing is booked yet.",
                "Raise a booking request (or book from the application while booking requests are off).", a.OfferAcceptedAt, SourceId: a.Id));

        var byId = facilities.ToDictionary(f => f.Id);
        BookingDashboardRow Req(FacilityBookingRequest r, string system, string owner, string reason, string next) =>
            new(r.Track, r.FacilityId, r.FacilityReference, r.BorrowerPartyName, r.Programme, r.Currency, r.Amount,
                FacilityBookingRequest.Describe(r.Status), system, owner, reason, next, r.SubmittedAt ?? r.DecidedAt ?? r.RequestedAt, r.Id);
        BookingDashboardRow Fac(CreditFacility f, string status, string system, string owner, string reason, string next, decimal? amount = null) =>
            new(f.Track, f.Id, f.FacilityReference, f.BorrowerPartyName, f.Programme, f.Currency, amount ?? f.ApprovedAmount, status,
                system, owner, reason, next, f.UpdatedAt, SourceId: f.SourceId);

        // 2. Booking requests (and drawdowns) waiting for their independent approval.
        var awaitingApproval = openRequests.Where(r => r.Status == FacilityBookingRequestStatus.AwaitingApproval)
            .Select(r => Req(r, BookingDashboardText.Crms, BookingDashboardText.BookingChecker,
                $"Raised by {r.RequestedByName}; needs a second person.", "Approve or reject it (the maker cannot)."))
            .Concat(facilities.SelectMany(f => f.Drawdowns.Where(d => d.Status == FacilityDrawdownStatus.AwaitingApproval).Select(d =>
                Fac(f, $"Drawdown {d.Sequence} awaiting approval", BookingDashboardText.Crms, BookingDashboardText.BookingChecker,
                    $"Drawdown {d.ExternalId} raised by {d.RequestedByName}.", "Approve or reject the drawdown.", d.Amount) with { DrawdownId = d.Id })))
            .Take(take).ToList();

        // 3. Booking instructions awaiting core banking.
        var awaitingCbs = openRequests.Where(r => r.Status is FacilityBookingRequestStatus.Approved or FacilityBookingRequestStatus.Submitted)
            .Select(r => r.Status == FacilityBookingRequestStatus.Approved
                ? Req(r, BookingDashboardText.Crms, BookingDashboardText.BookingOfficer, $"Approved by {r.CheckerName}; not yet sent.",
                    "Book it from the case: the approved instruction is sent.")
                : Req(r, BookingDashboardText.CoreBanking, BookingDashboardText.BookingOfficer,
                    r.LastOutcomeText ?? "Sent to core banking; waiting for the loan to be confirmed.",
                    "If it stays here, read the loan back (Resolve); never book again."))
            .Concat(facilities.Where(f => f.Status == CreditFacilityStatus.BookingPending)
                .Select(f =>
                {
                    var t = BookingDashboardText.ForFacility(f);
                    var since = HeldSince(f);
                    return Fac(f, since is null ? "Booking pending" : "Booking held in core banking", t.System, t.Owner,
                            f.Attempts.OrderByDescending(a => a.AttemptNumber).FirstOrDefault()?.ErrorText ?? t.Reason, t.Next)
                        with { Since = since ?? f.UpdatedAt, Waiting = CoreBankingHolds.Age(since ?? f.UpdatedAt, now) };
                }))
            .Take(take).ToList();

        // 4. Confirmed booked facilities.
        var booked = facilities.Where(f => f.Status is CreditFacilityStatus.Active or CreditFacilityStatus.Booked or CreditFacilityStatus.Overpaid)
            .Take(take).Select(f => Fac(f, f.Status.ToString(), BookingDashboardText.CoreBanking, "-",
                $"Loan {f.CbsLoanAccountNumber ?? f.CbsLoanId?.ToString()} booked{(f.BookingDate is { } d ? $" on {d:dd MMM yyyy}" : "")}.", "None.",
                f.BookedPrincipal)).ToList();

        // 5. Approved but undrawn amounts.
        var undrawn = facilities.Where(f => f.Status is CreditFacilityStatus.Active or CreditFacilityStatus.Booked && f.UndrawnAmount > 0)
            .Take(take).Select(f => Fac(f, $"{f.Currency} {f.UndrawnAmount:N2} undrawn", BookingDashboardText.Crms, BookingDashboardText.BookingOfficer,
                $"Limit {f.FacilityLimit:N2}, drawn {(f.DrawnPrincipal ?? 0m):N2}.",
                "Draw it when the financing is due (two people), or leave it undrawn.", f.UndrawnAmount)).ToList();

        // 6. Utilisation awaiting reconciliation: drawdowns sent but not confirmed, or approved and not sent.
        var utilisation = facilities.SelectMany(f => f.Drawdowns
                .Where(d => d.AwaitsCoreBanking || d.Status == FacilityDrawdownStatus.Approved)
                .Select(d => Fac(f, $"Drawdown {d.Sequence} {d.Status}",
                    d.Status == FacilityDrawdownStatus.Approved ? BookingDashboardText.Crms : BookingDashboardText.CoreBanking, BookingDashboardText.BookingOfficer,
                    d.Status == FacilityDrawdownStatus.Approved ? $"Drawdown {d.ExternalId} approved, not yet sent." : d.Note ?? $"Drawdown {d.ExternalId} not yet confirmed by core banking.",
                    d.Status switch
                    {
                        FacilityDrawdownStatus.Approved => "Send it to core banking.",
                        FacilityDrawdownStatus.AwaitingCoreBankingApproval =>
                            "Have core banking's checker approve or reject it, then read it back (Resolve); the nightly run also reads it. Never send it twice.",
                        _ => "Read it back (Resolve); never send it twice.",
                    }, d.Amount)
                    with
                    {
                        DrawdownId = d.Id,
                        Since = d.SubmittedAt ?? d.DecidedAt ?? d.RequestedAt,
                        Waiting = CoreBankingHolds.Age(d.SubmittedAt ?? d.DecidedAt ?? d.RequestedAt, now),
                    }))
            .Take(take).ToList();

        // 7. Duplicate booking exceptions: core banking answered with a loan other than the one the facility holds.
        var duplicates = facilities.SelectMany(f => f.Attempts
                .Where(a => a.CbsLoanId is not null && f.CbsLoanId is not null && a.CbsLoanId != f.CbsLoanId)
                .Select(a => Fac(f, "Second loan reported", BookingDashboardText.CoreBanking, BookingDashboardText.FinancialControl,
                    $"Core banking answered attempt {a.AttemptNumber} with loan {a.CbsLoanId}; the facility holds loan {f.CbsLoanId}.",
                    "Check both loans in core banking; reverse the duplicate there through the servicing workflow. Nothing is booked again.")))
            .Take(take).ToList();

        // 8. Unmatched core banking loans: loans core banking reported that no facility holds.
        var reported = facilities.SelectMany(f => f.Attempts.Where(a => a.CbsLoanId is not null).Select(a => (f, a.CbsLoanId!.Value))).ToList();
        var reportedIds = reported.Select(x => x.Item2).Distinct().ToList();
        var held = (await _db.CreditFacilities.AsNoTracking().Where(f => f.CbsLoanId != null && reportedIds.Contains(f.CbsLoanId!.Value))
            .Select(f => f.CbsLoanId!.Value).ToListAsync(ct)).ToHashSet();
        var unmatched = reported.Where(x => !held.Contains(x.Item2)).DistinctBy(x => x.Item2)
            .Select(x => Fac(x.f, $"Loan {x.Item2} unmatched", BookingDashboardText.CoreBanking, BookingDashboardText.FinancialControl,
                $"Core banking reported loan {x.Item2} for {x.f.FacilityReference}, but no facility holds it.",
                "Find the loan in core banking: link it (two people) if it is this case's, or have it closed there."))
            .Take(take).ToList();

        // 9. Programme-to-CRMS discrepancies: open reconciliation differences about the booking itself.
        var exceptions = await _db.ServicingReconciliationExceptions.AsNoTracking()
            .Where(x => x.Status == ServicingExceptionStatus.Open && ProgrammeTypes.Contains(x.ExceptionType))
            .OrderByDescending(x => x.LastSeenAt).Take(take).ToListAsync(ct);
        var discrepancies = exceptions.Select(x =>
        {
            byId.TryGetValue(x.FacilityId, out var f);
            return new BookingDashboardRow(f?.Track ?? FacilityTrack.Rhshf, x.FacilityId, x.FacilityReference, f?.BorrowerPartyName ?? "",
                f?.Programme, f?.Currency ?? "NGN", null, x.ExceptionType.ToString(),
                x.ExceptionType is ServicingExceptionType.BookedPrincipalMismatch or ServicingExceptionType.DrawnPrincipalMismatch
                    ? BookingDashboardText.CoreBanking : BookingDashboardText.Portal,
                x.Owner, $"{x.Detail} CRMS: {x.Expected}; other side: {x.Actual}.",
                "Resolve it in Servicing Reconciliation (two people); the loan's updates are held meanwhile.", x.LastSeenAt);
        }).ToList();

        // 10. Failed or uncertain booking outcomes.
        var failed = facilities.Where(f => f.Status is CreditFacilityStatus.PendingReconciliation or CreditFacilityStatus.BookingFailed)
            .Select(f => { var t = BookingDashboardText.ForFacility(f); return Fac(f, f.Status.ToString(), t.System, t.Owner, t.Reason, t.Next); })
            .Concat(openRequests.Where(r => r.Status is FacilityBookingRequestStatus.Failed or FacilityBookingRequestStatus.PendingReconciliation
                    or FacilityBookingRequestStatus.UnderInvestigation)
                .Select(r => Req(r, BookingDashboardText.CoreBanking,
                    r.InvestigationOwnerName ?? BookingDashboardText.BookingOfficer,
                    r.InvestigationReason ?? r.LastOutcomeText ?? "Core banking's answer is not settled.",
                    r.Status == FacilityBookingRequestStatus.UnderInvestigation ? "The named owner settles it with core banking; never book again."
                    : "Read the loan back (Resolve); if still unclear, put it under investigation with a named owner.")))
            .Take(take).ToList();

        return new BookingReconciliationDashboard(true, awaitingOffers.Take(take).ToList(), awaitingApproval, awaitingCbs, booked, undrawn,
            utilisation, duplicates, unmatched, discrepancies, failed);
    }
}
