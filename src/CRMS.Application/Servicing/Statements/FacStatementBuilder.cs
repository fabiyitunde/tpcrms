using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Statements;

/// <summary>Everything one statement is built from. Every input is the CRMS's append-only record of core banking.</summary>
/// <param name="Rows">The facility's mirror rows first seen at or before the statement's snapshot cut-off.</param>
/// <param name="Schedule">Core banking's schedule as the balance snapshot <paramref name="Projection"/> holds it.</param>
/// <param name="Projection">The available balance snapshot the statement is checked against; null when there is none.</param>
public sealed record FacStatementInputs(
    CreditFacility Facility,
    IReadOnlyList<LoanFinancialEvent> Rows,
    IReadOnlyList<ServicingScheduleRow> Schedule,
    LoanBalanceProjection? Projection,
    string ReconciliationStatus,
    OpeningBalanceCertificationView? Certification,
    IReadOnlyDictionary<long, FacGrainDetailDto> Grain,
    IReadOnlyDictionary<long, string> MixedGroups,
    IReadOnlyList<FacPendingItemDto> Pending,
    DateOnly From,
    DateOnly To,
    DateTime GeneratedAt,
    FacDocumentBranding Branding,
    bool IncludeCheckDetail);

/// <summary>
/// Builds a FAC loan statement from the CRMS's mirror of core banking (CRMS-LR-016 §9, §15; FAC-R010, RECON16, FAC-019).
/// <para>
/// The statement convention (D16-1 default): one line per core banking transaction, plus one line per instalment
/// falling due on core banking's schedule (that is when interest and charges become owed). Principal moves with
/// disbursements, repayments, write-offs and their reversals; interest, fees and penalties are owed when they fall due
/// and reduced by what repayments and waivers paid. Unapplied funds are core banking's overpayment credit. The running
/// balance is the total owed after each line. Accruals change nothing owed and are not listed.
/// </para>
/// <para>
/// The opening and closing positions are each worked out on their own from the same rows (everything valued before
/// the period starts; everything valued up to its end), never by adding the lines to the opening, so the check that
/// opening + movements = closing is a real one. The closing principal and unapplied funds must also agree with core
/// banking's own figures when the period runs to the day core banking was last read. A failed blocking check withholds
/// the statement: no figures are produced at all.
/// </para>
/// </summary>
public static class FacStatementBuilder
{
    public const string Issued = "ISSUED";
    public const string Withheld = "WITHHELD";

    public const string CheckArithmetic = "OPENING_PLUS_MOVEMENTS_EQUALS_CLOSING";
    public const string CheckPrincipal = "CLOSING_PRINCIPAL_AGREES_WITH_CORE_BANKING";
    public const string CheckUnapplied = "UNAPPLIED_FUNDS_AGREE_WITH_CORE_BANKING";
    public const string CheckTransactionBalance = "CLOSING_PRINCIPAL_AGREES_WITH_LAST_TRANSACTION";
    public const string CheckInterest = "INTEREST_DUE_AGREES_WITH_CORE_BANKING";
    public const string CheckReconciled = "RECORD_RECONCILED_WITH_CORE_BANKING";
    public const string CheckCertifiedOpening = "CERTIFIED_OPENING_AGREES_WITH_TRANSACTIONS";
    public const string CheckCertification = "OPENING_BALANCE_CERTIFIED";

    public const string WithheldNotReconciled = "NOT_RECONCILED";
    public const string WithheldMismatch = "MISMATCH";
    public const string WithheldUnderCertification = "UNDER_CERTIFICATION";
    public const string WithheldNotAvailable = "NOT_AVAILABLE";

    public const string UnavailableMessage = "Statement unavailable: awaiting financial reconciliation.";

    private readonly record struct Move(decimal Principal, decimal Interest, decimal Fees, decimal Penalties, decimal Unapplied)
    {
        public static readonly Move Zero = new(0, 0, 0, 0, 0);
        public static Move operator +(Move a, Move b) => new(a.Principal + b.Principal, a.Interest + b.Interest, a.Fees + b.Fees,
            a.Penalties + b.Penalties, a.Unapplied + b.Unapplied);
        public decimal Owed => Principal + Interest + Fees + Penalties;
        public FacStatementPositionDto ToDto() => new(Principal, Interest, Fees, Penalties, Unapplied);
    }

    private sealed record Item(DateOnly ValueDate, int Order, long TxId, int Revision, DateOnly TransactionDate, string Reference,
        string Description, string Category, decimal Amount, Move Move, LoanFinancialEvent? Row);

    public static FacStatementDto Build(FacStatementInputs x)
    {
        var f = x.Facility;
        var header = Header(f, x.Branding, x.From, x.To);
        var originals = x.Rows.Where(r => r.Revision == 0).GroupBy(r => r.CbsTransactionId).ToDictionary(g => g.Key, g => g.First());
        var reversedIds = x.Rows.Where(r => r.EventType == LoanFinancialEventType.Reversal).Select(r => r.CbsTransactionId).ToHashSet();

        var items = new List<Item>();
        var excluded = 0;
        foreach (var row in x.Rows)
        {
            var item = ItemOf(row, originals, x.Grain);
            if (item is null) excluded++;
            else items.Add(item);
        }
        foreach (var s in x.Schedule)
        {
            var due = new Move(0, R(s.InterestDue), R(s.FeesDue), R(s.PenaltiesDue), 0);
            if (due.Owed == 0) continue;
            items.Add(new Item(s.DueDate, 0, 0, s.Period, s.DueDate, $"INST-{s.Period}",
                $"Instalment {s.Period} falls due: interest{(s.FeesDue + s.PenaltiesDue != 0 ? " and charges" : "")}",
                "INSTALMENT_DUE", due.Owed, due, null));
        }

        // Opening and closing, each from the rows on its own side of the period.
        var opening = items.Where(i => i.ValueDate < x.From).Aggregate(Move.Zero, (a, i) => a + i.Move);
        var closing = items.Where(i => i.ValueDate <= x.To).Aggregate(Move.Zero, (a, i) => a + i.Move);
        var inPeriod = items.Where(i => i.ValueDate >= x.From && i.ValueDate <= x.To)
            .OrderBy(i => i.ValueDate).ThenBy(i => i.Order).ThenBy(i => i.TxId).ThenBy(i => i.Revision).ToList();

        var lines = new List<FacStatementLineDto>(inPeriod.Count);
        var running = opening.Owed;
        var movements = Move.Zero;
        foreach (var i in inPeriod)
        {
            running += i.Move.Owed;
            movements += i.Move;
            var row = i.Row;
            var payment = row is not null && FineractLoanTransaction.IsPaymentType(row.CbsTypeId);
            lines.Add(new FacStatementLineDto(
                lines.Count + 1, i.TransactionDate, i.ValueDate, i.Reference, i.Description, i.Category,
                i.Move.Owed > 0 ? "DEBIT" : i.Move.Owed < 0 ? "CREDIT" : "NONE",
                i.Amount, i.Move.Principal, i.Move.Interest, i.Move.Fees, i.Move.Penalties, i.Move.Unapplied, running,
                row?.CbsTransactionId,
                payment ? ServicingPortalVocabulary.Source(row!.Channel) : null,
                payment ? ServicingPortalVocabulary.Channel(row!.Channel) : null,
                row is null ? null : PostingReference(row),
                row is null ? "NONE"
                    : row.EventType == LoanFinancialEventType.Reversal ? "REVERSAL"
                    : row.Revision == 0 && reversedIds.Contains(row.CbsTransactionId) ? "REVERSED" : "NONE",
                row is { EventType: LoanFinancialEventType.Reversal or LoanFinancialEventType.RepaymentAdjustment } ? row.CbsTransactionId : null,
                row is null ? null : x.Grain.GetValueOrDefault(row.CbsTransactionId),
                row is null ? null : x.MixedGroups.GetValueOrDefault(row.CbsTransactionId)));
        }

        // ── Checks ───────────────────────────────────────────────────────────────────────────────────
        var checks = new List<FacStatementCheckDto>();
        string? D(string detail) => x.IncludeCheckDetail ? detail : null;
        var sum = opening + movements;
        var arithmetic = sum == closing;
        checks.Add(new(CheckArithmetic, arithmetic, true, D(arithmetic
            ? $"Opening {Money(opening.Owed)} + movements {Money(movements.Owed)} = closing {Money(closing.Owed)}."
            : $"Opening + movements gives principal {Money(sum.Principal)}, interest {Money(sum.Interest)}, fees {Money(sum.Fees)}, penalties " +
              $"{Money(sum.Penalties)}, unapplied {Money(sum.Unapplied)}; the closing position is principal {Money(closing.Principal)}, interest " +
              $"{Money(closing.Interest)}, fees {Money(closing.Fees)}, penalties {Money(closing.Penalties)}, unapplied {Money(closing.Unapplied)}.")));

        var reconciled = !string.Equals(x.ReconciliationStatus, "MISMATCH", StringComparison.OrdinalIgnoreCase);
        checks.Add(new(CheckReconciled, reconciled, true, D(reconciled
            ? $"The CRMS's record is {x.ReconciliationStatus} with core banking."
            : "The CRMS's record of this loan does not agree with core banking; BOA is reviewing the difference.")));

        var p = x.Projection;
        if (p is { IsAvailable: true } && x.To >= CreditFacility.BankDate(p.AsOf))
        {
            if (p.OutstandingPrincipal is { } cbsPrincipal)
            {
                var ok = closing.Principal == cbsPrincipal;
                checks.Add(new(CheckPrincipal, ok, true, D($"Statement {Money(closing.Principal)}; core banking {Money(cbsPrincipal)} as of {p.AsOf:yyyy-MM-dd HH:mm} UTC.")));
            }
            if (p.OverpaidCredit is { } cbsCredit)
            {
                var ok = closing.Unapplied == cbsCredit;
                checks.Add(new(CheckUnapplied, ok, true, D($"Statement {Money(closing.Unapplied)}; core banking {Money(cbsCredit)}.")));
            }
            if (p.PostedUnpaidInterest is { } cbsInterest)
            {
                // Informational: a repayment that pays interest ahead of its due date makes the due-basis figure differ.
                var ok = closing.Interest == cbsInterest;
                checks.Add(new(CheckInterest, ok, false, D($"Statement {Money(closing.Interest)}; core banking {Money(cbsInterest)} interest due and unpaid.")));
            }
        }
        // Core banking's own outstanding principal after the last transaction in the period. Only while no transaction
        // was reversed or re-allocated: core banking replays the loan then, and the figure it reported earlier is stale.
        if (!x.Rows.Any(r => r.EventType is LoanFinancialEventType.Reversal or LoanFinancialEventType.RepaymentAdjustment))
        {
            var last = x.Rows.Where(r => r.Revision == 0 && r.ValueDate <= x.To && r.OutstandingAfter is not null
                                         && (r.CbsTypeId == FineractLoanTransaction.Disbursement || FineractLoanTransaction.IsPaymentType(r.CbsTypeId)))
                .OrderBy(r => r.ValueDate).ThenBy(r => r.CbsTransactionId).LastOrDefault();
            if (last is not null)
            {
                var ok = closing.Principal == last.OutstandingAfter!.Value;
                checks.Add(new(CheckTransactionBalance, ok, true, D($"Statement {Money(closing.Principal)}; core banking reported {Money(last.OutstandingAfter.Value)} " +
                                                                     $"after transaction {last.CbsTransactionId}.")));
            }
        }

        var openingBasis = "TRANSACTIONS";
        if (x.Certification is { } cert)
        {
            var certified = cert.State == OpeningBalanceCertificationState.Certified;
            checks.Add(new(CheckCertification, certified, true, D(certified
                ? $"Opening balance certified{(cert.CertifiedAt is { } at ? $" on {at:yyyy-MM-dd}" : "")}{(cert.Reference is null ? "" : $" ({cert.Reference})")}."
                : "The historical opening balance is still under certification.")));
            if (certified && x.From == cert.OpeningDate)
            {
                openingBasis = "CERTIFIED_OPENING";
                var ok = cert.Principal is null || cert.Principal == opening.Principal;
                checks.Add(new(CheckCertifiedOpening, ok, true, D($"Certified opening principal {Money(cert.Principal ?? 0)}; core banking's transactions give {Money(opening.Principal)}.")));
            }
        }

        var failed = checks.FirstOrDefault(c => c.Blocking && !c.Passed);
        var (code, reason) = failed?.Name switch
        {
            null => ((string?)null, (string?)null),
            CheckCertification => (WithheldUnderCertification, "Opening position under certification: no statement can be issued until BOA certifies it."),
            CheckReconciled => (WithheldMismatch, UnavailableMessage),
            _ => (WithheldNotReconciled, UnavailableMessage),
        };

        var hash = Hash(f, x.From, x.To, opening, lines, closing);
        var notes = x.Branding.Footer
                    + (excluded > 0 ? $" {excluded} core banking entr{(excluded == 1 ? "y" : "ies")} that change nothing owed (interest accruals) {(excluded == 1 ? "is" : "are")} not listed." : "")
                    + (x.Pending.Count > 0 ? $" {x.Pending.Count} pending or held item{(x.Pending.Count == 1 ? " is" : "s are")} listed separately and included in no figure." : "");

        if (failed is not null)
            return new FacStatementDto(null, Withheld, code, reason, header, openingBasis, null, [], null, checks, x.ReconciliationStatus,
                x.GeneratedAt, p?.AsOf, p?.ProjectionVersion, Watermark(x.Rows), hash, x.Pending, notes);

        return new FacStatementDto(null, Issued, null, null, header, openingBasis, opening.ToDto(), lines, closing.ToDto(), checks,
            x.ReconciliationStatus, x.GeneratedAt, p?.AsOf, p?.ProjectionVersion, Watermark(x.Rows), hash, x.Pending, notes);
    }

    public static FacStatementHeaderDto Header(CreditFacility f, FacDocumentBranding branding, DateOnly? from, DateOnly? to) => new(
        "Bank of Agriculture", branding.Header, f.BorrowerPartyName, CreditFacility.Mask(f.BorrowerPartyId), f.FacilityReference, f.SourceReference,
        CreditFacility.Mask(f.CbsLoanAccountNumber), f.ProductCode, f.Programme, f.Season, f.Currency, from, to);

    public static long? Watermark(IEnumerable<LoanFinancialEvent> rows)
    {
        long? max = null;
        foreach (var r in rows)
            if (max is null || r.CbsTransactionId > max) max = r.CbsTransactionId;
        return max;
    }

    /// <summary>What one mirror row does to what is owed; null for a row that changes nothing owed (an accrual).</summary>
    private static Item? ItemOf(LoanFinancialEvent row, IReadOnlyDictionary<long, LoanFinancialEvent> originals, IReadOnlyDictionary<long, FacGrainDetailDto> grain)
    {
        var s = row.Split;
        Move move;
        string category;
        string description;
        var type = row.CbsTypeId;
        if (type == FineractLoanTransaction.Disbursement)
        {
            move = new Move(s.Principal, 0, 0, 0, 0);
            category = "DISBURSEMENT";
            description = "Loan disbursed";
        }
        else if (FineractLoanTransaction.IsPaymentType(type))
        {
            move = new Move(-s.Principal, -s.Interest, -s.Fees, -s.Penalties, s.Overpayment);
            var isGrain = row.Channel == RepaymentChannel.GrainOffset;
            category = isGrain ? "GRAIN_REPAYMENT" : "CASH_REPAYMENT";
            description = isGrain
                ? grain.GetValueOrDefault(row.CbsTransactionId) is { } g
                    ? $"Grain debt offset: GMP batch {g.BatchReference}, {g.Commodity ?? "commodity"} {g.QuantityMt:0.###} MT"
                    : "Grain debt offset"
                : row.Channel switch
                {
                    RepaymentChannel.StandingInstruction => "Repayment: nightly debit from your BOA account",
                    RepaymentChannel.Teller => "Repayment: cash at BOA",
                    RepaymentChannel.Api => "Repayment: posted by BOA",
                    _ => "Repayment received",
                };
        }
        else if (type is FineractLoanTransaction.WaiveInterest or FineractLoanTransaction.WaiveCharges)
        {
            move = new Move(0, -s.Interest, -s.Fees, -s.Penalties, 0);
            category = "WAIVER";
            description = type == FineractLoanTransaction.WaiveInterest ? "Interest waived" : "Charges waived";
        }
        else if (type == FineractLoanTransaction.WriteOff)
        {
            move = new Move(-s.Principal, -s.Interest, -s.Fees, -s.Penalties, 0);
            category = "WRITE_OFF";
            description = "Written off";
        }
        else if (type is FineractLoanTransaction.Refund or FineractLoanTransaction.RefundForActiveLoan or FineractLoanTransaction.CreditBalanceRefund)
        {
            move = new Move(0, 0, 0, 0, -s.Amount);
            category = "REFUND";
            description = "Credit refunded";
        }
        else
        {
            return null; // accruals and anything else that changes nothing owed
        }

        if (row.EventType == LoanFinancialEventType.Reversal)
        {
            category = "REVERSAL";
            description = $"Reversal of transaction {row.CbsTransactionId} ({description.ToLowerInvariant()})";
        }
        else if (row.EventType == LoanFinancialEventType.RepaymentAdjustment)
        {
            category = "ADJUSTMENT";
            description = $"Core banking re-allocated transaction {row.CbsTransactionId}";
        }

        var txDate = row.Revision == 0 ? row.PostingDate ?? row.ValueDate : CreditFacility.BankDate(row.FirstSeenAt);
        return new Item(row.ValueDate, 1, row.CbsTransactionId, row.Revision, txDate, row.ExternalId ?? $"CBS-{row.CbsTransactionId}",
            description, category, Math.Abs(s.Amount), move, row);
    }

    private static string PostingReference(LoanFinancialEvent row) =>
        row.ExternalId is null ? $"CBS {row.CbsTransactionId}" : $"CBS {row.CbsTransactionId} / {row.ExternalId}";

    /// <summary>SHA-256 of the canonical figures: a replay of the same snapshot gives the same hash (FAC-029).</summary>
    private static string Hash(CreditFacility f, DateOnly from, DateOnly to, Move opening, IReadOnlyList<FacStatementLineDto> lines, Move closing)
    {
        var sb = new StringBuilder();
        static string M(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        static string P(Move m) => $"{M(m.Principal)},{M(m.Interest)},{M(m.Fees)},{M(m.Penalties)},{M(m.Unapplied)}";
        sb.Append(f.FacilityReference).Append('|').Append(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|')
            .Append(to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|').Append(P(opening));
        foreach (var l in lines)
            sb.Append('|').Append(l.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',').Append(l.Reference).Append(',')
                .Append(l.Category).Append(',').Append(M(l.PrincipalMovement)).Append(',').Append(M(l.InterestMovement)).Append(',')
                .Append(M(l.FeeMovement)).Append(',').Append(M(l.PenaltyMovement)).Append(',').Append(M(l.UnappliedMovement)).Append(',')
                .Append(M(l.RunningBalance));
        sb.Append('|').Append(P(closing));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static string Money(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);
}
