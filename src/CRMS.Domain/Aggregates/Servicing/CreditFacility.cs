using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// Everything a facility is created from: who the borrower is, which case and cycle it comes from, and
/// what was approved. Built per track from the case at booking, or from stored records by the
/// back-fill, so both paths produce the same facility.
/// </summary>
/// <param name="Cycle">The RH-SHF review cycle. Corporate and NAMP cases book once, as cycle 1.</param>
/// <param name="RepaymentAccountNumber">The account core banking debits for repayments. Kept in full
/// for staff; only its last four digits leave the CRMS.</param>
public record CreditFacilityOrigin(
    FacilityTrack Track,
    Guid SourceId,
    int Cycle,
    string FacilityReference,
    string SourceReference,
    string BorrowerPartyName,
    string? BorrowerPartyId,
    FacilityBorrowerType BorrowerType,
    string? Programme,
    string? Season,
    Guid? OfferId,
    int? OfferVersion,
    Guid? ProductId,
    int? CbsProductId,
    string? ProductCode,
    string Currency,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    string? RepaymentAccountNumber,
    Guid? ProductVersionId = null,
    int? ProductVersionNumber = null,
    decimal? RequestedAmount = null,
    decimal? ApprovedEopAmount = null);

/// <summary>
/// The CRMS's record of one loan facility (CRMS-LR-003 FR-003, FR-004, FR-011), the same shape on all
/// three tracks. Core banking stays the ledger; this is the CRMS's identity for the loan, what was
/// approved against what was booked and drawn, and every booking attempt.
/// <para>
/// One per case and cycle. The facility id and reference never change once created, and a repeated
/// booking (a retry, a resend, a second officer) finds this record rather than making another: the
/// database holds that with unique indexes on the reference, on (track, source, cycle) and on the
/// core banking loan id.
/// </para>
/// </summary>
public class CreditFacility : AggregateRoot
{
    public const int SingleCycle = 1;

    public string FacilityReference { get; private set; } = string.Empty;
    public FacilityTrack Track { get; private set; }
    public Guid SourceId { get; private set; }
    public int Cycle { get; private set; }
    /// <summary>The case reference (RH-SHF) or application number (corporate, NAMP).</summary>
    public string SourceReference { get; private set; } = string.Empty;

    public string BorrowerPartyName { get; private set; } = string.Empty;
    /// <summary>RH-SHF: the portal's FAC id. Corporate: the customer id. NAMP has none of its own.</summary>
    public string? BorrowerPartyId { get; private set; }
    public FacilityBorrowerType BorrowerType { get; private set; }
    public string? Programme { get; private set; }
    public string? Season { get; private set; }
    public Guid? OfferId { get; private set; }
    public int? OfferVersion { get; private set; }

    public Guid? ProductId { get; private set; }
    public int? CbsProductId { get; private set; }
    public string? ProductCode { get; private set; }
    /// <summary>The product version in force on the booking date (CRMS-LR-002), set only while
    /// ProductVersioningEnabled is on. Never changed afterwards: a later version leaves it alone (CP-07).</summary>
    public Guid? ProductVersionId { get; private set; }
    public int? ProductVersionNumber { get; private set; }
    public string Currency { get; private set; } = "NGN";

    // Separate measures (FR-004). Nothing may assume they are equal, even where today they are.
    /// <summary>What the programme asked for (the case's requested amount), when known.</summary>
    public decimal? RequestedAmount { get; private set; }
    /// <summary>RH-SHF: the EOP total BOA approved operationally. Never the credit authority: the offer is
    /// (<see cref="ApprovedAmount"/>), and the two may differ (BK-01).</summary>
    public decimal? ApprovedEopAmount { get; private set; }
    /// <summary>The final credit offer: the credit authority.</summary>
    public decimal ApprovedAmount { get; private set; }
    public decimal FacilityLimit { get; private set; }
    /// <summary>The principal core banking holds on the loan. Null until a loan exists.</summary>
    public decimal? BookedPrincipal { get; private set; }
    /// <summary>The principal disbursed. Null until money has moved.</summary>
    public decimal? DrawnPrincipal { get; private set; }

    public long? CbsLoanId { get; private set; }
    public string? CbsLoanAccountNumber { get; private set; }
    public long? CbsClientId { get; private set; }
    public string? RepaymentAccountNumberMasked { get; private set; }
    /// <summary>The repayment account in full, for staff and for matching. Never sent out.</summary>
    public string? RepaymentAccountRef { get; private set; }

    /// <summary>The bank day core banking first held the loan.</summary>
    public DateOnly? BookingDate { get; private set; }
    /// <summary>Core banking's disbursement date: the day its interest and schedule run from. Only when
    /// core banking gave none is it the bank day the CRMS recorded the disbursement, and then
    /// <see cref="DisbursementDateFromCoreBanking"/> is false.</summary>
    public DateOnly? DisbursementDate { get; private set; }
    /// <summary>True when <see cref="DisbursementDate"/> is core banking's own date; false when core
    /// banking gave none and the CRMS's bank day stands in; null until disbursed.</summary>
    public bool? DisbursementDateFromCoreBanking { get; private set; }

    /// <summary>The last bank day whose standing-instruction history was read for this loan without error
    /// (CRMS-LR-005): the next read starts from it, so a failed debit is still found after the job
    /// was down for longer than the first-read window.</summary>
    public DateOnly? DebitHistoryReadThrough { get; private set; }

    public CreditFacilityStatus Status { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    // A loan core banking held before the CRMS (CRMS-LR-015). Null on a facility the CRMS booked itself.
    /// <summary>Under certification while the opening balance is not yet certified (its figures are provisional, never
    /// final, to staff and the portal); Certified once IC and FC certified it and it was activated.</summary>
    public FacilityOpeningBalanceStatus? OpeningBalanceStatus { get; private set; }
    /// <summary>The opening-balance certification that was activated.</summary>
    public Guid? OpeningBalanceCertificationId { get; private set; }
    public DateTime? OpeningBalanceCertifiedAt { get; private set; }
    /// <summary>The cutover date the opening balance is at: core banking transactions dated on or before it, up to
    /// <see cref="OpeningBalanceWatermark"/>, are in the opening balance and are never told again as new repayments.</summary>
    public DateOnly? OpeningBalanceCutoverDate { get; private set; }
    /// <summary>The last core banking transaction id counted in the certified opening balance.</summary>
    public long? OpeningBalanceWatermark { get; private set; }

    /// <summary>Concurrency token, raised on every change, so two writers cannot both apply a change
    /// read from the same version.</summary>
    public int Version { get; private set; }

    private readonly List<FacilityBookingAttempt> _attempts = [];
    public IReadOnlyList<FacilityBookingAttempt> Attempts => _attempts.AsReadOnly();

    /// <summary>Linked to a loan core banking held before the CRMS (CRMS-LR-003 FR-016), rather than booked by the CRMS.</summary>
    public bool LinkedToExistingLoan => _attempts.Any(a => a.Outcome == FacilityBookingOutcome.Linked);

    /// <summary>
    /// The opening-balance standing every reader goes by: what historical onboarding recorded, or, for a facility linked to an
    /// existing core banking loan before LR-015 recorded anything (a Wave B link), under certification. Nobody certified that
    /// loan's opening, so it is never treated as final. Null only for a facility the CRMS booked itself.
    /// </summary>
    public FacilityOpeningBalanceStatus? OpeningStanding =>
        OpeningBalanceStatus ?? (LinkedToExistingLoan ? FacilityOpeningBalanceStatus.UnderCertification : null);

    /// <summary>Booked through the CRMS itself: not historical, so never onboarded or certified as such.</summary>
    public bool BookedThroughCrms => OpeningStanding is null;

    private readonly List<FacilityDrawdown> _drawdowns = [];
    /// <summary>Drawdowns on the limit after booking (BD-04), each one core banking disbursement. Never deleted.</summary>
    public IReadOnlyList<FacilityDrawdown> Drawdowns => _drawdowns.AsReadOnly();

    /// <summary>What is still undrawn on the limit: the limit less what has been drawn.</summary>
    public decimal UndrawnAmount => Math.Max(0m, FacilityLimit - (DrawnPrincipal ?? 0m));

    /// <summary>Drawdowns asked for or under way and not yet confirmed or ended: held against the limit
    /// so two requests cannot together draw more than it.</summary>
    public decimal CommittedDrawdowns => _drawdowns.Where(d => d.IsOpen).Sum(d => d.Amount);

    private CreditFacility() { }

    public static Result<CreditFacility> Create(CreditFacilityOrigin origin)
    {
        if (string.IsNullOrWhiteSpace(origin.FacilityReference))
            return Result.Failure<CreditFacility>("A facility needs a reference.");
        if (origin.SourceId == Guid.Empty)
            return Result.Failure<CreditFacility>("A facility needs the case it comes from.");
        if (origin.Cycle < 1)
            return Result.Failure<CreditFacility>("A facility's cycle starts at 1.");
        if (origin.ApprovedAmount <= 0)
            return Result.Failure<CreditFacility>("A facility needs an approved amount.");
        // CRMS-LR-002 AP-02: every booked facility names its one legal borrower.
        if (string.IsNullOrWhiteSpace(origin.BorrowerPartyName))
            return Result.Failure<CreditFacility>("A facility needs its legal borrower's name.");
        if (string.IsNullOrWhiteSpace(origin.Currency))
            return Result.Failure<CreditFacility>("A facility needs a currency.");
        // BI-02: the limit is never above the credit authority without an approved amendment.
        if (origin.FacilityLimit > origin.ApprovedAmount)
            return Result.Failure<CreditFacility>("A facility's limit cannot be above the amount approved.");
        if (origin.RequestedAmount is < 0 || origin.ApprovedEopAmount is < 0)
            return Result.Failure<CreditFacility>("A requested or EOP amount cannot be negative.");

        var account = string.IsNullOrWhiteSpace(origin.RepaymentAccountNumber) ? null : origin.RepaymentAccountNumber.Trim();
        return Result.Success(new CreditFacility
        {
            FacilityReference = origin.FacilityReference.Trim(),
            Track = origin.Track,
            SourceId = origin.SourceId,
            Cycle = origin.Cycle,
            SourceReference = origin.SourceReference,
            BorrowerPartyName = origin.BorrowerPartyName.Trim(),
            BorrowerPartyId = origin.BorrowerPartyId,
            BorrowerType = origin.BorrowerType,
            Programme = origin.Programme,
            Season = origin.Season,
            OfferId = origin.OfferId,
            OfferVersion = origin.OfferVersion,
            ProductId = origin.ProductId,
            CbsProductId = origin.CbsProductId,
            ProductCode = origin.ProductCode,
            ProductVersionId = origin.ProductVersionId,
            ProductVersionNumber = origin.ProductVersionNumber,
            Currency = NormaliseCurrency(origin.Currency).Code,
            ApprovedAmount = origin.ApprovedAmount,
            FacilityLimit = origin.FacilityLimit > 0 ? origin.FacilityLimit : origin.ApprovedAmount,
            RequestedAmount = origin.RequestedAmount,
            ApprovedEopAmount = origin.ApprovedEopAmount,
            RepaymentAccountRef = account,
            RepaymentAccountNumberMasked = Mask(account),
            Status = CreditFacilityStatus.BookingRequested,
            UpdatedAt = DateTime.UtcNow,
            Version = 1,
        });
    }

    public const string DefaultCurrency = "NGN";

    /// <summary>
    /// The facility's currency as a three-letter ISO code, which is all its column holds. A case's own
    /// currency field allows more ("ngn ", "NGN - Naira"): it is trimmed and upper-cased, and its leading
    /// three letters taken when they stand alone. Anything else is recorded as NGN, and
    /// <c>Valid</c> is false so the caller can log it.
    /// </summary>
    public static (string Code, bool Valid) NormaliseCurrency(string? currency)
    {
        var value = (currency ?? string.Empty).Trim().ToUpperInvariant();
        var letters = 0;
        while (letters < value.Length && value[letters] is >= 'A' and <= 'Z')
            letters++;
        return letters == 3 ? (value[..3], true) : (DefaultCurrency, false);
    }

    /// <summary>The last four digits, the rest starred: what the portal may show the FAC.</summary>
    public static string? Mask(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber))
            return null;
        var digits = accountNumber.Trim();
        return digits.Length <= 4 ? digits : new string('*', digits.Length - 4) + digits[^4..];
    }

    /// <summary>Nigeria keeps West Africa Time all year (UTC+1, no daylight saving), so the bank day of
    /// a UTC instant is a fixed shift.</summary>
    public static DateOnly BankDate(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(1));

    public bool IsLive => Status is CreditFacilityStatus.Active or CreditFacilityStatus.Settled
        or CreditFacilityStatus.Overpaid or CreditFacilityStatus.Cancelled;

    /// <summary>
    /// Records one booking attempt and moves the facility to what core banking said.
    /// <para>
    /// A facility that is already live is never moved back by a later attempt: a resend after the loan
    /// disbursed only adds to the history. A failure after core banking has created a loan leaves the
    /// status alone, since the loan still exists. A loan id different from the one already held is
    /// recorded and sends the facility to reconciliation rather than being taken.
    /// </para>
    /// </summary>
    /// <returns>True when this attempt is the one that made the facility live.</returns>
    public bool RecordAttempt(FacilityBookingAttemptDetails details)
    {
        var at = details.AttemptedAt ?? DateTime.UtcNow;
        var error = details.ErrorText;

        var conflict = CbsLoanId is { } held && details.CbsLoanId is { } reported && held != reported;
        if (conflict)
            error = Join(error,
                $"Core Banking answered with loan {details.CbsLoanId}, but this facility already holds loan {CbsLoanId}. Not taken.");

        _attempts.Add(new FacilityBookingAttempt(
            Id, _attempts.Count + 1, at, details.ActorUserId, details.ActorLabel, details.Outcome,
            details.CbsLoanId, details.CbsLoanAccountNumber, details.Resumed, error, details.Exposure));

        var wasLive = IsLive;
        if (conflict)
        {
            if (!wasLive)
                Status = CreditFacilityStatus.PendingReconciliation;
            Touch();
            return false;
        }

        if (details.CbsLoanId is { } loanId)
        {
            CbsLoanId = loanId;
            BookingDate ??= BankDate(at);
            // A loan approved for its limit and not drawn (BD-04) owes nothing yet (BD-01): booked principal waits for
            // the first confirmed drawdown.
            if (!details.ApprovedLimitOnly)
                BookedPrincipal ??= details.Principal ?? ApprovedAmount;
        }
        if (!string.IsNullOrWhiteSpace(details.CbsLoanAccountNumber))
            CbsLoanAccountNumber = details.CbsLoanAccountNumber;
        if (details.CbsClientId is { } clientId)
            CbsClientId = clientId;

        if (!wasLive)
        {
            switch (details.Outcome)
            {
                case FacilityBookingOutcome.Disbursed:
                case FacilityBookingOutcome.BackFilled:
                    Status = CreditFacilityStatus.Active;
                    if (DisbursementDate is null)
                    {
                        DisbursementDate = details.DisbursedOn ?? BankDate(at);
                        DisbursementDateFromCoreBanking = details.DisbursedOn is not null;
                    }
                    DrawnPrincipal ??= details.Principal ?? BookedPrincipal ?? ApprovedAmount;
                    BookedPrincipal ??= DrawnPrincipal;
                    BookingDate ??= DisbursementDate;
                    break;
                case FacilityBookingOutcome.CreatedNotDisbursed:
                    Status = details.CoreBankingApproved ? CreditFacilityStatus.Booked : CreditFacilityStatus.BookingPending;
                    break;
                case FacilityBookingOutcome.AwaitingCoreBankingApproval:
                    Status = CreditFacilityStatus.BookingPending;
                    break;
                case FacilityBookingOutcome.OutcomeUnconfirmed:
                    Status = CreditFacilityStatus.PendingReconciliation;
                    break;
                case FacilityBookingOutcome.Failed:
                    if (CbsLoanId is null)
                        Status = CreditFacilityStatus.BookingFailed;
                    break;
            }
        }

        Touch();
        var becameLive = !wasLive && IsLive;
        // A loan found already disbursed by the back-fill is history, not news: nobody is told again.
        if (becameLive && details.Outcome != FacilityBookingOutcome.BackFilled)
            AddDomainEvent(new CreditFacilityBookedEvent(Id, Track, SourceId, Cycle));
        return becameLive;
    }

    /// <summary>Marks a facility whose case was closed as repaid. Used by the back-fill only; settling a
    /// live loan is the repayment module's job, from core banking's figures.</summary>
    public void MarkSettledFromClosedCase()
    {
        if (Status != CreditFacilityStatus.Active)
            return;
        Status = CreditFacilityStatus.Settled;
        Touch();
    }

    /// <summary>
    /// Core banking has closed the loan with its obligations met and the CRMS's record of it reconciles
    /// with nothing left open (CRMS-LR-005 SL-T20). The caller checks both; only an active facility
    /// moves. True when this call settled it.
    /// </summary>
    public bool MarkSettledFromCoreBanking()
    {
        if (Status != CreditFacilityStatus.Active)
            return false;
        Status = CreditFacilityStatus.Settled;
        Touch();
        return true;
    }

    /// <summary>
    /// Core banking holds more than the loan owed (OVERPAID, CRMS-LR-011 MX-OVERPAID): the facility is Overpaid, not
    /// settled, until the refund is done. Only an active facility moves. True when this call moved it.
    /// </summary>
    public bool MarkOverpaidFromCoreBanking()
    {
        if (Status != CreditFacilityStatus.Active)
            return false;
        Status = CreditFacilityStatus.Overpaid;
        Touch();
        return true;
    }

    /// <summary>
    /// Core banking no longer reports the loan as overpaid and holds it active again (the repayment that took it over was
    /// reversed, so the borrower owes money once more): the facility follows core banking back to Active. Only an
    /// overpaid facility moves. True when this call moved it.
    /// </summary>
    public bool MarkActiveFromCoreBanking()
    {
        if (Status != CreditFacilityStatus.Overpaid)
            return false;
        Status = CreditFacilityStatus.Active;
        Touch();
        return true;
    }

    /// <summary>
    /// A confirmed reversal (CRMS-LR-014 REV-029) took a repayment off a loan the CRMS had recorded as settled, and core banking
    /// holds the loan active again: the facility is reopened, under the correction that did it, so the borrower is seen to owe
    /// money again. Only a settled facility moves, and only once core banking says the loan is active. True when this call moved it.
    /// </summary>
    public bool ReopenAfterReversal(bool coreBankingHoldsItActive)
    {
        if (Status != CreditFacilityStatus.Settled || !coreBankingHoldsItActive)
            return false;
        Status = CreditFacilityStatus.Active;
        Touch();
        return true;
    }

    /// <summary>
    /// An overpaid loan whose refund core banking confirmed, and which core banking then closed with everything
    /// reconciled and nothing open (MX-SETTLE): settled. The caller checks all of it. True when this call settled it.
    /// </summary>
    public bool MarkSettledAfterRefund()
    {
        if (Status != CreditFacilityStatus.Overpaid)
            return false;
        Status = CreditFacilityStatus.Settled;
        Touch();
        return true;
    }

    /// <summary>
    /// Records that the standing-instruction history was read without error up to <paramref name="through"/>.
    /// Never moves back. Not a change to the loan, so the facility's version is left alone and a booking
    /// recorded at the same moment is not refused because of it.
    /// </summary>
    public void RecordDebitHistoryRead(DateOnly through)
    {
        if (DebitHistoryReadThrough is { } held && held >= through)
            return;
        DebitHistoryReadThrough = through;
    }

    // ── Drawdowns on the limit (CRMS-LR-003 FR-004, FR-008, BD-04) ─────────────────────────────

    /// <summary>The core banking reference a drawdown is sent under: the facility's reference and its number.</summary>
    public string DrawdownExternalId(int sequence) => $"{FacilityReference}-DD{sequence}";

    /// <summary>
    /// Records a request to draw part of the limit. The facility must hold a core banking loan, and the
    /// amount must fit in what is undrawn after every drawdown already asked for (BI-02): two requests
    /// cannot together draw more than the limit. Supplier commitments and unassigned inputs are never a
    /// drawdown (BI-09, BI-10): only this, approved and confirmed by core banking, moves drawn principal.
    /// </summary>
    public Result<FacilityDrawdown> RequestDrawdown(decimal amount, DateOnly valueDate, string? utilisationReference,
        Guid requestedByUserId, string requestedByName, DateTime nowUtc)
    {
        if (requestedByUserId == Guid.Empty)
            return Result.Failure<FacilityDrawdown>("Sign in again to request a drawdown.");
        if (CbsLoanId is null)
            return Result.Failure<FacilityDrawdown>("The facility has no core banking loan yet; it must be booked before it can be drawn.");
        if (Status is not (CreditFacilityStatus.Booked or CreditFacilityStatus.Active))
            return Result.Failure<FacilityDrawdown>($"A facility that is {Status} cannot be drawn.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            return Result.Failure<FacilityDrawdown>("A drawdown is a positive amount with at most two decimal places.");
        var room = UndrawnAmount - CommittedDrawdowns;
        if (amount > room)
            return Result.Failure<FacilityDrawdown>(
                $"{Currency} {amount:N2} is more than is left to draw on the limit ({Currency} {room:N2} after drawdowns already asked for).");

        var sequence = _drawdowns.Count + 1;
        var drawdown = new FacilityDrawdown(Id, sequence, DrawdownExternalId(sequence), amount, valueDate,
            string.IsNullOrWhiteSpace(utilisationReference) ? null : utilisationReference.Trim(), requestedByUserId, requestedByName, nowUtc);
        _drawdowns.Add(drawdown);
        Touch();
        return Result.Success(drawdown);
    }

    public FacilityDrawdown? FindDrawdown(Guid drawdownId) => _drawdowns.FirstOrDefault(d => d.Id == drawdownId);

    /// <summary>
    /// Core banking confirmed the drawdown's disbursement. Counted once, by the drawdown and by core banking's
    /// transaction id (BI-05): a repeated confirmation, or one for a transaction already counted, changes nothing.
    /// Drawn principal grows by what core banking disbursed, and booked principal follows it (BD-01: the loan is
    /// owed from core banking's confirmed disbursement).
    /// </summary>
    /// <returns>True when this call counted the drawdown.</returns>
    public bool ConfirmDrawdown(Guid drawdownId, long cbsTransactionId, DateOnly disbursedOn, decimal disbursedAmount, DateTime nowUtc)
    {
        var d = FindDrawdown(drawdownId);
        if (d is null || d.Status == FacilityDrawdownStatus.Confirmed)
            return false;
        if (_drawdowns.Any(x => x.CbsTransactionId == cbsTransactionId && x.Id != drawdownId))
            return false;
        d.Confirm(cbsTransactionId, disbursedOn, disbursedAmount, nowUtc);
        DrawnPrincipal = (DrawnPrincipal ?? 0m) + disbursedAmount;
        BookedPrincipal = DrawnPrincipal;
        DisbursementDate ??= disbursedOn;
        DisbursementDateFromCoreBanking ??= true;
        if (Status == CreditFacilityStatus.Booked)
            Status = CreditFacilityStatus.Active;
        Touch();
        return true;
    }

    /// <summary>Moves a drawdown on (approved, sent, unconfirmed, failed, rejected, cancelled) and raises the version.</summary>
    public Result ChangeDrawdown(Guid drawdownId, Func<FacilityDrawdown, Result> change)
    {
        var d = FindDrawdown(drawdownId);
        if (d is null)
            return Result.Failure("That drawdown is not on this facility.");
        var r = change(d);
        if (r.IsSuccess)
            Touch();
        return r;
    }

    // ── Linking a loan core banking already holds (FR-016) ──────────────────────────────────────

    /// <summary>
    /// Ties a loan core banking already holds (a Wet Season or other historical loan) to this facility, after
    /// two people approved the link. Nothing is posted: the figures are core banking's, read back. A facility
    /// that already holds a different loan, or is already live, is not relinked (BI-11). No booking event is
    /// raised: the loan is history, not news.
    /// </summary>
    public Result LinkExistingLoan(long cbsLoanId, string? accountNumber, long? cbsClientId, decimal principal, decimal disbursed,
        DateOnly? disbursedOn, CreditFacilityStatus coreBankingStatus, Guid actorUserId, string actorName, DateTime nowUtc)
    {
        if (CbsLoanId is { } held && held != cbsLoanId)
            return Result.Failure($"This facility already holds core banking loan {held}; it cannot be linked to loan {cbsLoanId}.");
        if (IsLive && CbsLoanId == cbsLoanId)
            return Result.Failure("This loan is already linked to this facility.");
        if (IsLive)
            return Result.Failure("This facility is already booked.");
        if (principal <= 0)
            return Result.Failure("Core banking shows no principal on that loan.");

        _attempts.Add(new FacilityBookingAttempt(Id, _attempts.Count + 1, nowUtc, actorUserId, Cap(actorName), FacilityBookingOutcome.Linked,
            cbsLoanId, accountNumber, resumed: false, $"Linked to an existing core banking loan; nothing was posted.", null));
        CbsLoanId = cbsLoanId;
        if (!string.IsNullOrWhiteSpace(accountNumber))
            CbsLoanAccountNumber = accountNumber;
        CbsClientId ??= cbsClientId;
        BookedPrincipal = principal;
        DrawnPrincipal = disbursed > 0 ? disbursed : null;
        DisbursementDate ??= disbursedOn;
        DisbursementDateFromCoreBanking ??= disbursedOn is not null ? true : null;
        BookingDate ??= disbursedOn ?? BankDate(nowUtc);
        Status = coreBankingStatus;
        // A loan the CRMS never booked has no certified opening balance until CRMS-LR-015 certifies one.
        OpeningBalanceStatus ??= FacilityOpeningBalanceStatus.UnderCertification;
        Touch();
        return Result.Success();
    }

    // ── Historical opening balance (CRMS-LR-015) ──────────────────────────────────────────────────

    /// <summary>The facility is being onboarded as a historical loan: never booked through the CRMS, and its opening balance
    /// is not final until certified. A certified facility stays certified.</summary>
    public void MarkOpeningUnderCertification()
    {
        if (OpeningBalanceStatus is not null)
            return;
        OpeningBalanceStatus = FacilityOpeningBalanceStatus.UnderCertification;
        Touch();
    }

    /// <summary>
    /// Records the certified opening balance at activation (H-ACT): which certification, the cutover and the watermark.
    /// Nothing is posted: core banking's balance stands. Once only; a facility already certified on another certification is
    /// refused.
    /// </summary>
    public Result RecordCertifiedOpening(Guid certificationId, DateOnly cutover, long? watermark, DateTime nowUtc)
    {
        if (OpeningBalanceStatus == FacilityOpeningBalanceStatus.Certified)
            return OpeningBalanceCertificationId == certificationId
                ? Result.Success()
                : Result.Failure("This facility's opening balance is already certified on another certification.");
        OpeningBalanceStatus = FacilityOpeningBalanceStatus.Certified;
        OpeningBalanceCertificationId = certificationId;
        OpeningBalanceCertifiedAt = nowUtc;
        OpeningBalanceCutoverDate = cutover;
        OpeningBalanceWatermark = watermark;
        Touch();
        return Result.Success();
    }

    /// <summary>Whether a core banking transaction is part of the certified opening balance, so it is never told again as a new
    /// repayment (H-CUT, HIST-017): dated on or before the cutover and no later than the watermark.</summary>
    public bool InCertifiedOpening(long cbsTransactionId, DateOnly valueDate) =>
        OpeningBalanceStatus == FacilityOpeningBalanceStatus.Certified && OpeningBalanceCutoverDate is { } cut
        && valueDate <= cut && (OpeningBalanceWatermark is null || cbsTransactionId <= OpeningBalanceWatermark);

    private static string? Cap(string? value) => value is null || value.Length <= 100 ? value : value[..100];

    private void Touch()
    {
        UpdatedAt = DateTime.UtcNow;
        Version++;
    }

    private static string? Join(string? a, string b) => string.IsNullOrWhiteSpace(a) ? b : $"{a} {b}";
}

/// <summary>Raised once, when a booking first leaves the facility live (the loan disbursed).</summary>
public record CreditFacilityBookedEvent(Guid CreditFacilityId, FacilityTrack Track, Guid SourceId, int Cycle) : DomainEvent;

/// <summary>What one booking attempt reports, as the booking path saw it.</summary>
public record FacilityBookingAttemptDetails(
    FacilityBookingOutcome Outcome,
    Guid? ActorUserId,
    string? ActorLabel,
    long? CbsLoanId = null,
    string? CbsLoanAccountNumber = null,
    long? CbsClientId = null,
    bool Resumed = false,
    bool CoreBankingApproved = false,
    decimal? Principal = null,
    string? ErrorText = null,
    FacilityExposureResult? Exposure = null,
    DateTime? AttemptedAt = null,
    DateOnly? DisbursedOn = null,
    bool ApprovedLimitOnly = false);

/// <summary>
/// What the party-exposure lookup found for the borrower just before booking (FR-015). Recorded, never
/// acted on here: whether an exposure should stop a booking is a credit-policy decision, and the rules
/// that already stop one run earlier in each track.
/// </summary>
/// <param name="OtherBorrowerFacilities">Open facilities elsewhere in the CRMS on which this party is
/// the borrower, not counting this case.</param>
/// <param name="OtherRelationships">Open facilities on which the party is something other than the
/// borrower: guarantor, director, signatory or beneficiary.</param>
public record FacilityExposureResult(
    string MatchStatus,
    int OtherBorrowerFacilities,
    int OtherRelationships,
    decimal? ActiveDirectOutstanding,
    decimal? ActiveContingentExposure,
    string? Error = null);
