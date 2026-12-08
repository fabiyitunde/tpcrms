using System.Text.Json.Serialization;

namespace CRMS.Application.Servicing.Statements;

// What the FAC loan dashboard reads (CRMS-LR-016): the FAC's portfolio and register, each facility's summary and
// balance, its schedule, its pending and held items, and its statements and schedule documents. Every figure is core
// banking's as the CRMS last read it; nothing here works a balance out or changes one.

/// <summary>Totals for one currency. Never added across currencies (FAC-025, MOD-1).</summary>
/// <param name="Complete">False when a facility in this currency has no current balance: its figures are left out of the
/// totals, never counted as zero, and <paramref name="FacilitiesWithoutCurrentBalance"/> says how many.</param>
public sealed record FacPortfolioCurrencyTotalsDto(
    string Currency,
    int Facilities,
    decimal ApprovedLimits,
    decimal DrawnPrincipal,
    decimal OutstandingPrincipal,
    decimal TotalOutstandingObligation,
    decimal ConfirmedRepayments,
    decimal CurrentlyDue,
    decimal Overdue,
    DateOnly? NextRepaymentDate,
    int FacilitiesWithoutCurrentBalance,
    bool Complete);

/// <summary>One facility in the FAC's register (MOD-2).</summary>
public sealed record FacFacilityRegisterRowDto(
    string FacilityReference,
    string CaseReference,
    int Cycle,
    string? Programme,
    string? Season,
    string? Product,
    string Status,
    string Currency,
    decimal ApprovedAmount,
    DateOnly? BookingDate,
    DateOnly? MaturityDate,
    bool BalanceAvailable,
    decimal? TotalOutstandingObligation,
    DateOnly? NextDueDate,
    string ReconciliationStatus,
    string OpeningBalanceStatus);

/// <summary>A FAC's loans (Journey A, MOD-1, MOD-2). An approved offer is never here: only loans core banking holds.</summary>
public sealed record FacPortfolioDto(
    string FacId,
    bool HasBookedFacility,
    string? Message,
    IReadOnlyList<FacPortfolioCurrencyTotalsDto> Totals,
    int TotalFacilities,
    int Page,
    int PageSize,
    IReadOnlyList<FacFacilityRegisterRowDto> Facilities);

/// <summary>Filters and paging for the register.</summary>
public sealed record FacPortfolioQuery(
    string FacId,
    string? Programme = null,
    string? Season = null,
    string? Status = null,
    string? Currency = null,
    string? Product = null,
    string? Search = null,
    int Page = 1,
    int PageSize = 20);

/// <summary>The loan's contract terms as core banking booked them (Journey B).</summary>
public sealed record FacFacilityTermsDto(
    decimal? AnnualInterestRate,
    string? InterestMethod,
    string? AmortizationMethod,
    int? TenorInstalments,
    string? RepaymentFrequency,
    int? RepaymentEvery,
    int? GraceOnPrincipalPeriods,
    int? GraceOnInterestPeriods,
    DateOnly? FirstDueDate,
    DateOnly? MaturityDate);

/// <summary>
/// The balance, each figure under its own label (Journey D, §6). Shown only while the read is fresher than the bank's
/// freshness limit; otherwise <see cref="Available"/> is false, every figure is null and <see cref="Message"/> reads
/// "Balance temporarily unavailable — awaiting financial reconciliation". Never zero in place of a figure.
/// </summary>
public sealed record FacBalanceDto(
    bool Available,
    string? Message,
    string ReconciliationStatus,
    bool IsStale,
    int FreshnessHours,
    DateTime? AsOf,
    DateTime? LastAvailableAsOf,
    DateTime? LastReconciledAt,
    int? ProjectionVersion,
    decimal? FacilityLimit,
    decimal? DrawnPrincipal,
    decimal? OutstandingPrincipal,
    decimal? PostedUnpaidInterest,
    /// <summary>Accrued by core banking and not yet charged to an instalment: labelled "accrued, not yet posted".</summary>
    decimal? AccruedUnpostedInterest,
    decimal? UnpaidCharges,
    decimal? TotalOutstandingObligation,
    decimal? AmountCurrentlyDue,
    decimal? AmountOverdue,
    int? DaysInArrears,
    decimal? UnappliedFunds,
    decimal? ConfirmedRepayments,
    DateOnly? NextDueDate,
    decimal? NextDueAmount);

/// <summary>
/// A historical facility's opening balance (FAC-R009, FAC-015, FAC-016, OB-4): NOT_HISTORICAL when the whole history is in
/// the CRMS's mirror; UNDER_CERTIFICATION with no figures while LR-015 is certifying it; CERTIFIED with its figures.
/// </summary>
public sealed record FacOpeningBalanceDto(
    string Status,
    bool Authoritative,
    string? Message,
    DateOnly? OpeningDate,
    decimal? Principal,
    decimal? Interest,
    decimal? Fees,
    decimal? Penalties,
    DateTime? CertifiedAt,
    string? Reference);

/// <summary>One facility's page (Journey B and D): what was booked, its terms, its balance and its opening position.</summary>
public sealed record FacFacilitySummaryDto(
    string FacilityReference,
    string CaseReference,
    int Cycle,
    string? Programme,
    string? Season,
    string? Product,
    int? ProductVersion,
    string Currency,
    string Status,
    decimal ApprovedFacilityAmount,
    decimal FacilityLimit,
    decimal? ConfirmedDrawnPrincipal,
    string? LoanAccountMasked,
    string? RepaymentAccountMasked,
    DateOnly? BookingDate,
    DateOnly? DisbursementDate,
    FacFacilityTermsDto? Terms,
    FacBalanceDto Balance,
    FacOpeningBalanceDto OpeningBalance,
    /// <summary>False while anything the figures depend on is not authoritative: a balance not available or stale,
    /// a mismatch with core banking, or an opening balance still under certification.</summary>
    bool Authoritative,
    int PendingItems);

/// <summary>
/// Something that is not (yet) a confirmed repayment and so is in no balance (FAC-R007, FAC-013, MOD-7): grain held or
/// waiting for approval or posting, cash received but not yet applied or in suspense, money reserved, a payment notice, a
/// failed nightly debit, or a difference BOA is reviewing. Internal notes are never included.
/// </summary>
public sealed record FacPendingItemDto(
    string Kind,
    string Status,
    string Reference,
    DateOnly? Date,
    decimal? Amount,
    string Currency,
    string Description);

public sealed record FacPendingItemsDto(string FacilityReference, string Currency, IReadOnlyList<FacPendingItemDto> Items);

/// <summary>An opening or closing position. <see cref="Total"/> is what the borrower owes (principal, interest, fees,
/// penalties); unapplied funds are core banking's credit on the loan, shown apart.</summary>
public sealed record FacStatementPositionDto(decimal Principal, decimal Interest, decimal Fees, decimal Penalties, decimal Unapplied)
{
    public decimal Total => Principal + Interest + Fees + Penalties;
}

/// <summary>A grain repayment's commodity facts (OB-5): the GMP batch, commodity, tonnes and the approved valuation.</summary>
public sealed record FacGrainDetailDto(string AllocationReference, string BatchReference, string? Commodity, decimal QuantityMt,
    string? ValuationReference, decimal? ConfirmedAmount);

/// <summary>
/// One statement line (§9 transaction details): a core banking transaction from the CRMS's mirror, or an instalment
/// falling due on core banking's schedule (interest and charges become owed). Movements are signed: positive adds to
/// what is owed (debit), negative reduces it (credit). <see cref="RunningBalance"/> is the total owed after the line.
/// </summary>
public sealed record FacStatementLineDto(
    int Sequence,
    DateOnly TransactionDate,
    DateOnly ValueDate,
    string Reference,
    string Description,
    string Category,
    string Effect,
    decimal Amount,
    decimal PrincipalMovement,
    decimal InterestMovement,
    decimal FeeMovement,
    decimal PenaltyMovement,
    decimal UnappliedMovement,
    decimal RunningBalance,
    long? CbsTransactionId,
    string? Source,
    string? Channel,
    string? PostingReference,
    string ReversalStatus,
    long? ReversesCbsTransactionId,
    FacGrainDetailDto? Grain,
    string? MixedGroup);

/// <summary>One check made before a statement is issued. A failed blocking check withholds the statement.</summary>
public sealed record FacStatementCheckDto(string Name, bool Passed, bool Blocking,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail);

/// <summary>The statement header (§9): BOA's identity, the borrower and facility, the period.</summary>
public sealed record FacStatementHeaderDto(
    string BankName,
    string Title,
    string BorrowerName,
    string? BorrowerIdMasked,
    string FacilityReference,
    string CaseReference,
    string? LoanAccountMasked,
    string? Product,
    string? Programme,
    string? Season,
    string Currency,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo);

/// <summary>Signed addresses for the PDF and Excel files of an issued document, valid for a few hours.</summary>
public sealed record FacDocumentLinksDto(string Pdf, string Excel, DateTime ExpiresAt);

/// <summary>
/// A loan statement (Journey F, §9). ISSUED only when every blocking check passed: the opening position plus the
/// movements equals the closing position, the closing principal and unapplied funds agree with core banking, the record
/// is not in mismatch, and any historical opening balance is certified and agrees with core banking's transactions.
/// WITHHELD otherwise, with no figures at all: a statement that does not add up is never produced (RECON16).
/// </summary>
public sealed record FacStatementDto(
    string? Reference,
    string Outcome,
    string? WithheldCode,
    string? WithheldReason,
    FacStatementHeaderDto Header,
    string OpeningBasis,
    FacStatementPositionDto? Opening,
    IReadOnlyList<FacStatementLineDto> Lines,
    FacStatementPositionDto? Closing,
    IReadOnlyList<FacStatementCheckDto> Checks,
    string ReconciliationStatus,
    DateTime GeneratedAt,
    DateTime? DataAsOf,
    int? ProjectionVersion,
    long? Watermark,
    string ContentHash,
    IReadOnlyList<FacPendingItemDto> Pending,
    string Notes,
    FacDocumentLinksDto? Downloads = null);

/// <summary>One instalment on the schedule document (Journey C, §7).</summary>
public sealed record FacScheduleLineDto(
    int Instalment,
    DateOnly DueDate,
    decimal? OpeningPrincipal,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal ChargesDue,
    decimal TotalDue,
    decimal Paid,
    decimal Outstanding,
    string Status,
    decimal? ClosingPrincipal);

/// <summary>
/// The loan's repayment schedule as a document (§7, §10): core banking's schedule, from the active recorded version where
/// schedule versions are on, otherwise from the CRMS's last read. Basis BOOKED; INDICATIVE only for a version the CRMS
/// holds back (staff only), which is marked "Indicative / Not booked" and never served to the portal.
/// </summary>
public sealed record FacScheduleDocumentDto(
    string? Reference,
    bool Available,
    string? Message,
    FacStatementHeaderDto Header,
    string Basis,
    string BasisLabel,
    Guid? ScheduleId,
    int? ScheduleVersion,
    DateOnly? EffectiveDate,
    string? Fingerprint,
    FacFacilityTermsDto? Terms,
    IReadOnlyList<FacScheduleLineDto> Lines,
    decimal TotalPrincipal,
    decimal TotalInterest,
    decimal TotalCharges,
    decimal TotalDue,
    string ReconciliationStatus,
    DateTime GeneratedAt,
    DateTime? DataAsOf,
    string Notes,
    FacDocumentLinksDto? Downloads = null);

/// <summary>The portal's request for a statement (POST). <see cref="RequestId"/> is the portal's own id: the same id again
/// returns the same statement; the same id for another period is refused.</summary>
public sealed record FacStatementRequest(string FacId, string RequestId, DateOnly From, DateOnly To, string? RequestedBy = null,
    string? RequestedByName = null, int? Cycle = null);

/// <summary>The portal's request for a schedule document (POST).</summary>
public sealed record FacScheduleDocumentRequest(string FacId, string RequestId, string? RequestedBy = null, string? RequestedByName = null,
    int? Cycle = null);

/// <summary>A document file ready to send.</summary>
public sealed record FacDocumentFile(byte[] Content, string ContentType, string FileName);

/// <summary>Wording printed on every document (D16-1), from the servicing policy.</summary>
public sealed record FacDocumentBranding(string Header, string Footer);

/// <summary>One issued document, for the staff audit list.</summary>
public sealed record FacStatementRecordDto(Guid Id, string Reference, string Kind, string Outcome, string? WithheldCode, DateOnly? PeriodFrom,
    DateOnly? PeriodTo, string ReconciliationStatus, int? ProjectionVersion, decimal? OpeningTotal, decimal? ClosingTotal, int LineCount,
    string Audience, string RequestedByName, DateTime GeneratedAt, string ContentHash);

/// <summary>One access to a document, allowed or refused, for the staff audit list.</summary>
public sealed record FacDocumentAccessDto(DateTime At, string Audience, string ActorId, string? ActorName, string? StatementReference, string? Kind,
    string Format, string Action, string Outcome, string? Reason, long? ByteCount);

/// <summary>Everything the staff panel on the Repayments tab shows.</summary>
public sealed record FacStatementsPanelDto(bool Enabled, FacFacilitySummaryDto? Summary, FacPendingItemsDto? Pending,
    IReadOnlyList<FacStatementRecordDto> Documents, IReadOnlyList<FacDocumentAccessDto> Access);
