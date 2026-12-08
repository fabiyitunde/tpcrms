using System.Globalization;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Historical;

/// <summary>Who a historical facility is, as the reconstruction checks evidence against it (CRMS-LR-015 H-ID).</summary>
public sealed record HistoricalIdentity(string? FacId, string? Programme, string? Season, long? CbsLoanId, string? CbsLoanAccountNumber, string Currency);

/// <summary>One difference the reconstruction found, held in the exception register under the onboarding (H-EXC).</summary>
/// <param name="Subject">What it is about, within the onboarding: a core banking transaction, an evidence record or a figure.</param>
public sealed record HistoricalFinding(ServicingExceptionType Type, string Subject, string Expected, string Actual, string Detail);

/// <summary>What one reconstruction produced: the figures at the cutover, the watermark, every source record's attribution,
/// the differences, and the hash a certification relies on.</summary>
public sealed record HistoricalReconstructionResult(
    HistoricalOpeningFigures Figures,
    long? Watermark,
    IReadOnlyList<HistoricalAttributionDraft> Attributions,
    IReadOnlyList<HistoricalFinding> Findings,
    string Hash,
    HistoricalClassification Classification);

/// <summary>
/// Rebuilds a historical facility's opening position at the cutover from core banking's own transactions, and checks the
/// portal's evidence against it (CRMS-LR-015 H-BAL, H-F1 to H-F3, H-CUT, H-SUPP, H-REPAY). Pure: it reads nothing and writes
/// nothing, so the same inputs always give the same figures and the same hash (HIST-029).
/// <list type="bullet">
/// <item>Only core banking's transactions move a figure. Evidence from the portal corroborates or is held; it never adds a
/// drawdown or takes off a repayment (H2: a supplier or financing payment is not drawn principal).</item>
/// <item>Opening principal = confirmed disbursements − confirmed principal repaid + authorised adjustments (H-F1).</item>
/// <item>Opening total = principal + posted unpaid interest + approved unpaid charges + other authorised (H-F2). Interest accrued
/// and not yet due is kept apart and never added in (H-F3).</item>
/// <item>A transaction dated after the cutover is a new event, never an opening-balance item; one reversed in core banking
/// counts for nothing (its net effect); each transaction counts once, by its id (HIST-005 to HIST-010).</item>
/// <item>The result is checked against core banking's own summary rolled back to the cutover; any difference is a finding
/// that blocks certification (HIST-019, DOD-06).</item>
/// </list>
/// </summary>
public static class HistoricalReconstruction
{
    public static HistoricalReconstructionResult Reconstruct(
        HistoricalIdentity identity,
        FineractLoanWithTransactions? loan,
        DateOnly cutover,
        IReadOnlyList<HistoricalEvidenceRecord> evidence,
        string? packHash,
        IReadOnlySet<(string Source, string Id)> claimedElsewhere,
        long? grainOffsetPaymentTypeId,
        IEnumerable<HistoricalFinding>? extraFindings = null)
    {
        var atts = new List<HistoricalAttributionDraft>();
        var findings = new List<HistoricalFinding>();

        decimal drawn = 0, principalRepaid = 0, adjustments = 0, interestPaid = 0, interestWaived = 0, chargesPaid = 0, chargesWaived = 0;
        decimal overpaid = 0, refunded = 0, repaid = 0, cash = 0, grain = 0, reversals = 0, accrued = 0;
        decimal disbursedAfter = 0, principalAfter = 0, interestAfter = 0, chargesAfter = 0;
        var anyAccrual = false;
        long? watermark = null;
        var countedPayments = new Dictionary<string, FineractLoanTransaction>(StringComparer.OrdinalIgnoreCase);
        var reversedPayments = new Dictionary<string, FineractLoanTransaction>(StringComparer.OrdinalIgnoreCase);
        var countedDisbursements = new Dictionary<string, FineractLoanTransaction>(StringComparer.OrdinalIgnoreCase);

        foreach (var tx in loan?.Transactions.OrderBy(t => t.Id) ?? Enumerable.Empty<FineractLoanTransaction>())
        {
            var (type, component) = Classify(tx.TypeId);
            var id = tx.Id.ToString(CultureInfo.InvariantCulture);
            var isPayment = FineractLoanTransaction.IsPaymentType(tx.TypeId);
            HistoricalAttributionDraft Att(HistoricalAttributionStatus s, string reason) =>
                new(HistoricalSources.CoreBanking, id, type, component, tx.Amount, tx.Date, s, reason, tx.ExternalId);
            if (claimedElsewhere.Contains((HistoricalSources.CoreBanking, id)))
            {
                atts.Add(Att(HistoricalAttributionStatus.Duplicate, "Already counted for another historical facility."));
                findings.Add(new(isPayment ? ServicingExceptionType.HistoricalDuplicateRepayment : ServicingExceptionType.HistoricalDuplicateFacility,
                    $"CBS:{id}", "counted once", "counted for another facility",
                    $"Core banking transaction {id} is already counted in another historical facility's opening balance."));
                continue;
            }

            if (tx.Date > cutover)
            {
                atts.Add(Att(HistoricalAttributionStatus.AfterCutover, "After the cutover: a new event, not part of the opening balance."));
                if (tx.ManuallyReversed) continue;
                if (tx.TypeId == FineractLoanTransaction.Disbursement) disbursedAfter += tx.Amount;
                else if (isPayment || tx.TypeId == GoodwillCredit)
                {
                    principalAfter += tx.PrincipalPortion;
                    interestAfter += tx.InterestPortion;
                    chargesAfter += tx.FeeChargesPortion + tx.PenaltyChargesPortion;
                }
                else if (type == HistoricalSourceType.CoreBankingAdjustment)
                    principalAfter += tx.PrincipalPortion;
                continue;
            }

            watermark = watermark is { } w ? Math.Max(w, tx.Id) : tx.Id;
            if (tx.ManuallyReversed)
            {
                atts.Add(Att(HistoricalAttributionStatus.Excluded, "Reversed in core banking: its net effect is nil."));
                if (isPayment)
                {
                    reversals += tx.Amount;
                    reversedPayments[id] = tx;
                    if (!string.IsNullOrWhiteSpace(tx.ExternalId)) reversedPayments[tx.ExternalId.Trim()] = tx;
                }
                continue;
            }

            switch (type)
            {
                case HistoricalSourceType.CoreBankingDisbursement:
                    drawn += tx.Amount;
                    countedDisbursements[id] = tx;
                    if (!string.IsNullOrWhiteSpace(tx.ExternalId)) countedDisbursements[tx.ExternalId.Trim()] = tx;
                    break;
                case HistoricalSourceType.CoreBankingRepayment:
                    repaid += tx.Amount;
                    principalRepaid += tx.PrincipalPortion;
                    interestPaid += tx.InterestPortion;
                    chargesPaid += tx.FeeChargesPortion + tx.PenaltyChargesPortion;
                    overpaid += tx.OverpaymentPortion;
                    if (RepaymentChannelRules.Infer(tx, grainOffsetPaymentTypeId) == RepaymentChannel.GrainOffset) grain += tx.Amount;
                    else cash += tx.Amount;
                    countedPayments[id] = tx;
                    if (!string.IsNullOrWhiteSpace(tx.ExternalId)) countedPayments[tx.ExternalId.Trim()] = tx;
                    break;
                case HistoricalSourceType.CoreBankingAccrual:
                    anyAccrual = true;
                    accrued += tx.InterestPortion > 0 ? tx.InterestPortion : tx.Amount;
                    break;
                case HistoricalSourceType.CoreBankingAdjustment when tx.TypeId == GoodwillCredit:
                    // An approved goodwill credit (CRMS-LR-013 FT-008) settles the loan like a payment but is an authorised
                    // adjustment, not the borrower's money: its principal is an adjustment, its interest and fees are paid.
                    adjustments -= tx.PrincipalPortion;
                    interestPaid += tx.InterestPortion;
                    chargesPaid += tx.FeeChargesPortion + tx.PenaltyChargesPortion;
                    overpaid += tx.OverpaymentPortion;
                    break;
                case HistoricalSourceType.CoreBankingAdjustment:
                    adjustments -= tx.PrincipalPortion;
                    if (tx.TypeId == FineractLoanTransaction.WaiveInterest)
                        interestWaived += tx.InterestPortion > 0 ? tx.InterestPortion : tx.Amount;
                    else interestWaived += tx.InterestPortion;
                    if (tx.TypeId == FineractLoanTransaction.WaiveCharges)
                        chargesWaived += tx.FeeChargesPortion + tx.PenaltyChargesPortion > 0 ? tx.FeeChargesPortion + tx.PenaltyChargesPortion : tx.Amount;
                    else chargesWaived += tx.FeeChargesPortion + tx.PenaltyChargesPortion;
                    break;
                case HistoricalSourceType.CoreBankingRefund:
                    refunded += tx.Amount;
                    break;
            }
            atts.Add(Att(HistoricalAttributionStatus.Counted, "Confirmed by core banking."));
        }

        // As at the cutover, from core banking's schedule: what had fallen due, less what had been paid toward it.
        var periods = loan?.Loan.RepaymentSchedule ?? [];
        var dueByCut = periods.Where(p => Day(p.DueDate) <= cutover).ToList();
        var overdueByCut = periods.Where(p => Day(p.DueDate) < cutover).ToList();
        var openingPrincipal = drawn - principalRepaid + adjustments;
        var postedUnpaidInterest = Math.Max(0m, dueByCut.Sum(p => p.InterestDue) - interestPaid - interestWaived);
        var charges = Math.Max(0m, dueByCut.Sum(p => p.FeeChargesDue + p.PenaltyChargesDue) - chargesPaid - chargesWaived);
        var principalDueUnpaid = Math.Max(0m, dueByCut.Sum(p => p.PrincipalDue) - principalRepaid + adjustments);
        var due = principalDueUnpaid + postedUnpaidInterest + charges;
        var overdue = Math.Max(0m, overdueByCut.Sum(p => p.PrincipalDue) - principalRepaid + adjustments)
                      + Math.Max(0m, overdueByCut.Sum(p => p.InterestDue) - interestPaid - interestWaived)
                      + Math.Max(0m, overdueByCut.Sum(p => p.FeeChargesDue + p.PenaltyChargesDue) - chargesPaid - chargesWaived);
        decimal? accruedUnposted = anyAccrual ? Math.Max(0m, accrued - dueByCut.Sum(p => p.InterestDue)) : null;
        var unapplied = Math.Max(0m, overpaid - refunded);
        var openingTotal = openingPrincipal + postedUnpaidInterest + charges;

        // Core banking's own figures rolled back to the cutover: an independent check of the reconstruction (DOD-06).
        decimal? cbsPrincipal = null, cbsInterestPaid = null, cbsChargesPaid = null, cbsDisbursed = null;
        if (loan is not null)
        {
            var s = loan.Loan.Summary;
            if (loan.Loan.SummaryReported)
            {
                cbsPrincipal = s.PrincipalOutstanding - disbursedAfter + principalAfter;
                cbsInterestPaid = s.InterestPaid - interestAfter;
                cbsChargesPaid = s.FeeChargesPaid + s.PenaltyChargesPaid - chargesAfter;
                cbsDisbursed = s.PrincipalDisbursed - disbursedAfter;
                if (cbsPrincipal != openingPrincipal)
                    findings.Add(new(ServicingExceptionType.HistoricalPrincipalMismatch, "principal", Money(openingPrincipal), Money(cbsPrincipal.Value),
                        "The opening principal rebuilt from core banking's transactions differs from core banking's outstanding principal at the cutover."));
                if (cbsInterestPaid != interestPaid)
                    findings.Add(new(ServicingExceptionType.HistoricalInterestMismatch, "interest", Money(interestPaid), Money(cbsInterestPaid.Value),
                        "The interest paid by the cutover, from the transactions, differs from core banking's interest paid."));
                if (cbsChargesPaid != chargesPaid)
                    findings.Add(new(ServicingExceptionType.HistoricalChargeMismatch, "charges", Money(chargesPaid), Money(cbsChargesPaid.Value),
                        "The charges paid by the cutover, from the transactions, differ from core banking's charges paid."));
                if (cbsDisbursed != drawn)
                    findings.Add(new(ServicingExceptionType.HistoricalMissingDisbursement, "disbursed", Money(drawn), Money(cbsDisbursed.Value),
                        "The disbursements found by the cutover do not add up to what core banking says it disbursed."));
            }
            else if (loan.Loan.StatusCode >= ServicingReconciliationRules.CbsActive)
            {
                findings.Add(new(ServicingExceptionType.HistoricalPrincipalMismatch, "principal", Money(openingPrincipal), "no summary",
                    "Core banking gave no summary for the loan, so the opening principal cannot be checked against it."));
            }
        }

        // The portal's evidence: corroborates, or is held. It never moves a figure.
        decimal supplierFinancing = 0;
        var usedCbs = new HashSet<long>();
        foreach (var r in evidence.OrderBy(r => r.SourceRecordId, StringComparer.Ordinal))
        {
            var sourceType = HistoricalEvidenceRecordTypes.SourceTypeOf(r.RecordType);
            var subject = $"REC:{r.SourceRecordId}";
            HistoricalAttributionDraft Ev(HistoricalFinancialComponent c, HistoricalAttributionStatus s, string reason, string? rec = null) =>
                new(r.Source, r.SourceRecordId, sourceType, c, r.Amount, r.Date, s, reason, rec ?? r.CbsReference);
            var component = ComponentOf(r.RecordType);

            if (!Same(r.FacId, identity.FacId))
            {
                atts.Add(Ev(component, HistoricalAttributionStatus.Rejected, "Another FAC's record."));
                findings.Add(new(ServicingExceptionType.HistoricalWrongBorrower, subject, identity.FacId ?? "", r.FacId ?? "",
                    $"Evidence record {r.SourceRecordId} names another FAC. It is not counted for this one."));
                continue;
            }
            if (!Same(r.Season, identity.Season))
            {
                atts.Add(Ev(component, HistoricalAttributionStatus.Rejected, "Another season's record."));
                findings.Add(new(ServicingExceptionType.HistoricalWrongSeason, subject, identity.Season ?? "", r.Season ?? "",
                    $"Evidence record {r.SourceRecordId} is for another season."));
                continue;
            }
            if (!Same(r.Programme, identity.Programme))
            {
                atts.Add(Ev(component, HistoricalAttributionStatus.Rejected, "Another programme's record."));
                findings.Add(new(ServicingExceptionType.HistoricalWrongProgramme, subject, identity.Programme ?? "", r.Programme ?? "",
                    $"Evidence record {r.SourceRecordId} is for another programme."));
                continue;
            }
            if (claimedElsewhere.Contains((r.Source, r.SourceRecordId)))
            {
                atts.Add(Ev(component, HistoricalAttributionStatus.Duplicate, "Already counted for another historical facility."));
                findings.Add(new(r.RecordType switch
                {
                    HistoricalEvidenceRecordTypes.Tranche => ServicingExceptionType.HistoricalLegacyTrancheDuplication,
                    HistoricalEvidenceRecordTypes.Repayment => ServicingExceptionType.HistoricalDuplicateRepayment,
                    _ => ServicingExceptionType.HistoricalSupplierAttributionConflict,
                }, subject, "used once", "used by another facility",
                    $"Evidence record {r.SourceRecordId} ({r.RecordType}) is already counted for another facility. It is never counted twice."));
                continue;
            }

            var cbsMatch = Find(r.CbsReference, r.RecordType == HistoricalEvidenceRecordTypes.Disbursement ? countedDisbursements : countedPayments);
            if (r.AfterCutover || r.Date > cutover)
            {
                atts.Add(Ev(component, HistoricalAttributionStatus.AfterCutover, "After the cutover: a new event, not part of the opening balance."));
                if (cbsMatch is not null)
                    findings.Add(new(ServicingExceptionType.HistoricalCutoverOverlap, subject, "after the cutover", $"counted in the opening (transaction {cbsMatch.Id})",
                        $"Evidence record {r.SourceRecordId} is marked after the cutover, but core banking transaction {cbsMatch.Id} it names is dated on or before it. " +
                        "It is counted once, in the opening balance; never again as a new event."));
                continue;
            }

            switch (r.RecordType)
            {
                case HistoricalEvidenceRecordTypes.Eop:
                case HistoricalEvidenceRecordTypes.CreditCase:
                    atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly, "Programme history: no liability (HFC-006)."));
                    break;
                case HistoricalEvidenceRecordTypes.LoanBooking:
                    if (loan is not null && (Same(r.CbsReference, loan.Loan.AccountNo, required: true) || Same(r.CbsReference, loan.Loan.Id.ToString(CultureInfo.InvariantCulture), required: true)
                                             || Same(r.CbsReference, loan.ExternalId, required: true)))
                        atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly, "Confirms the core banking booking."));
                    else
                    {
                        atts.Add(Ev(component, HistoricalAttributionStatus.Held, "Names a core banking booking this loan is not."));
                        findings.Add(new(ServicingExceptionType.HistoricalMissingFacilityReference, subject, identity.CbsLoanAccountNumber ?? "no loan",
                            r.CbsReference ?? "none", $"The portal's booking record {r.SourceRecordId} names core banking reference {r.CbsReference ?? "(none)"}, " +
                                                     "which is not this facility's loan."));
                    }
                    break;
                case HistoricalEvidenceRecordTypes.SupplierPayment:
                case HistoricalEvidenceRecordTypes.FinancingPayment:
                case HistoricalEvidenceRecordTypes.Tranche:
                    supplierFinancing += r.Amount;
                    if (r.Classification == "HFC-003" || string.Equals(r.Purpose, "UNKNOWN", StringComparison.OrdinalIgnoreCase))
                    {
                        atts.Add(Ev(component, HistoricalAttributionStatus.Held, "Purpose unknown: a reconciliation hold (HFC-003)."));
                        findings.Add(new(ServicingExceptionType.HistoricalUnclassifiedFinancing, subject, "a classified purpose", r.Purpose ?? r.Classification ?? "unknown",
                            $"Financing record {r.SourceRecordId} has no attributable purpose. It is held until BOA Finance classifies it."));
                    }
                    else
                        atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly,
                            "Kept apart from the loan: a supplier or financing payment is never drawn principal (H2)."));
                    break;
                case HistoricalEvidenceRecordTypes.GrainSettlement:
                    atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly,
                        "A grain settlement is not a loan repayment unless core banking posted one."));
                    break;
                case HistoricalEvidenceRecordTypes.Repayment:
                    if (cbsMatch is not null)
                    {
                        if (!usedCbs.Add(cbsMatch.Id))
                        {
                            atts.Add(Ev(component, HistoricalAttributionStatus.Duplicate, $"Core banking transaction {cbsMatch.Id} is already evidenced by another record."));
                            findings.Add(new(ServicingExceptionType.HistoricalDuplicateRepayment, subject, "one record per repayment", $"transaction {cbsMatch.Id} twice",
                                $"Evidence record {r.SourceRecordId} names a repayment another record already names. It is deducted once, from core banking."));
                        }
                        else
                            atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly, $"Counted once, as core banking transaction {cbsMatch.Id}.",
                                cbsMatch.Id.ToString(CultureInfo.InvariantCulture)));
                    }
                    else if (Find(r.CbsReference, reversedPayments) is { } reversed)
                        atts.Add(Ev(component, HistoricalAttributionStatus.Excluded, $"Core banking reversed transaction {reversed.Id}: its net effect is nil."));
                    else
                    {
                        atts.Add(Ev(component, HistoricalAttributionStatus.Excluded, "Unverified: core banking holds no such repayment. It never reduces the opening balance."));
                        findings.Add(new(ServicingExceptionType.HistoricalMissingRepayment, subject, "a core banking repayment", "none",
                            $"Evidence record {r.SourceRecordId} shows a repayment of {Money(r.Amount)} that core banking does not hold. It is not deducted."));
                    }
                    break;
                case HistoricalEvidenceRecordTypes.Disbursement:
                    if (cbsMatch is not null)
                        atts.Add(Ev(component, HistoricalAttributionStatus.InformationOnly, $"Counted once, as core banking disbursement {cbsMatch.Id}."));
                    else
                    {
                        atts.Add(Ev(component, HistoricalAttributionStatus.Excluded, "Unconfirmed: core banking holds no such disbursement. It is never drawn principal."));
                        findings.Add(new(ServicingExceptionType.HistoricalMissingDisbursement, subject, "a core banking disbursement", "none",
                            $"Evidence record {r.SourceRecordId} shows a disbursement of {Money(r.Amount)} that core banking does not hold. It is not counted."));
                    }
                    break;
            }
        }

        if (extraFindings is not null)
            findings.AddRange(extraFindings);

        var figures = new HistoricalOpeningFigures(
            ApprovedLimit: R(loan is null ? 0m : loan.Loan.ApprovedPrincipal > 0 ? loan.Loan.ApprovedPrincipal : loan.Loan.Principal),
            DrawnPrincipal: R(drawn), PrincipalRepaid: R(principalRepaid), AuthorisedAdjustments: R(adjustments), OpeningPrincipal: R(openingPrincipal),
            PostedUnpaidInterest: R(postedUnpaidInterest), AccruedUnpostedInterest: accruedUnposted is { } a ? R(a) : null, ChargesOutstanding: R(charges),
            OtherAuthorised: 0m, OpeningTotal: R(openingTotal), Due: R(due), Overdue: R(overdue), UnappliedCash: R(unapplied),
            ConfirmedRepayments: R(repaid), CashRepaid: R(cash), GrainRepaid: R(grain), ConfirmedReversals: R(reversals), InterestPaid: R(interestPaid),
            ChargesPaid: R(chargesPaid), SupplierFinancingTotal: R(supplierFinancing),
            CbsPrincipalAtCutover: cbsPrincipal is { } cp ? R(cp) : null, CbsInterestPaidAtCutover: cbsInterestPaid is { } ci ? R(ci) : null,
            CbsChargesPaidAtCutover: cbsChargesPaid is { } cc ? R(cc) : null, CbsDisbursedAtCutover: cbsDisbursed is { } cd ? R(cd) : null);

        var classification = Classify(loan, figures, findings, evidence);
        var hash = Hash(identity, cutover, watermark, figures, atts, packHash);
        return new HistoricalReconstructionResult(figures, watermark, atts, findings, hash, classification);
    }

    /// <summary>
    /// The snapshot hash: SHA-256 over the identity, the cutover, the watermark, every opening figure, the pack hash, and every
    /// attribution on or before the cutover. What happens after the cutover is a new event and never changes it; anything
    /// before it that changes (a late arrival, a reversal, a changed pack) does, and needs a new certification (HIST-023).
    /// </summary>
    public static string Hash(HistoricalIdentity id, DateOnly cutover, long? watermark, HistoricalOpeningFigures f,
        IEnumerable<HistoricalAttributionDraft> attributions, string? packHash)
    {
        static string M(decimal? v) => HistoricalHashing.Money(v);
        var lines = new List<string>
        {
            "LR015-SNAPSHOT-1",
            $"loan={id.CbsLoanId}|fac={id.FacId}|programme={id.Programme}|season={id.Season}|currency={id.Currency}",
            $"cutover={HistoricalHashing.Day(cutover)}|watermark={watermark}",
            string.Join("|", M(f.ApprovedLimit), M(f.DrawnPrincipal), M(f.PrincipalRepaid), M(f.AuthorisedAdjustments), M(f.OpeningPrincipal),
                M(f.PostedUnpaidInterest), M(f.AccruedUnpostedInterest), M(f.ChargesOutstanding), M(f.OtherAuthorised), M(f.OpeningTotal), M(f.Due),
                M(f.Overdue), M(f.UnappliedCash), M(f.ConfirmedRepayments), M(f.CashRepaid), M(f.GrainRepaid), M(f.ConfirmedReversals),
                M(f.InterestPaid), M(f.ChargesPaid), M(f.SupplierFinancingTotal), M(f.CbsPrincipalAtCutover), M(f.CbsInterestPaidAtCutover),
                M(f.CbsChargesPaidAtCutover), M(f.CbsDisbursedAtCutover)),
            $"pack={packHash?.ToLowerInvariant()}",
        };
        lines.AddRange(attributions.Where(a => a.Status != HistoricalAttributionStatus.AfterCutover)
            .OrderBy(a => a.SourceSystem, StringComparer.Ordinal).ThenBy(a => a.SourceRecordId, StringComparer.Ordinal)
            .Select(a => string.Join("|", a.SourceSystem, a.SourceRecordId, a.SourceType, a.Component, M(a.Amount), HistoricalHashing.Day(a.ValueDate), a.Status)));
        return HistoricalHashing.Sha256(string.Join("\n", lines));
    }

    private static HistoricalClassification Classify(FineractLoanWithTransactions? loan, HistoricalOpeningFigures f, List<HistoricalFinding> findings,
        IReadOnlyList<HistoricalEvidenceRecord> evidence)
    {
        if (findings.Any(x => x.Type is ServicingExceptionType.HistoricalDuplicateFacility))
            return HistoricalClassification.DuplicateOrConflicting;
        if (findings.Any(x => x.Type is ServicingExceptionType.HistoricalUnclassifiedFinancing))
            return HistoricalClassification.FinancingWithoutAttribution;
        if (loan is null)
            return evidence.Any(r => r.RecordType is HistoricalEvidenceRecordTypes.LoanBooking or HistoricalEvidenceRecordTypes.CreditCase)
                ? HistoricalClassification.CreditApprovedNoBooking
                : HistoricalClassification.ProgrammeHistoryOnly;
        return loan.Loan.StatusCode is >= 600 and < 700 && f.OpeningTotal == 0
            ? HistoricalClassification.FullySettled
            : HistoricalClassification.BookedInCoreBanking;
    }

    private static (HistoricalSourceType, HistoricalFinancialComponent) Classify(int typeId) => typeId switch
    {
        FineractLoanTransaction.Disbursement => (HistoricalSourceType.CoreBankingDisbursement, HistoricalFinancialComponent.DrawnPrincipal),
        _ when FineractLoanTransaction.IsPaymentType(typeId) => (HistoricalSourceType.CoreBankingRepayment, HistoricalFinancialComponent.PrincipalRepayment),
        FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting => (HistoricalSourceType.CoreBankingAccrual, HistoricalFinancialComponent.AccruedInterest),
        FineractLoanTransaction.WaiveInterest or FineractLoanTransaction.WaiveCharges or FineractLoanTransaction.WriteOff or GoodwillCredit =>
            (HistoricalSourceType.CoreBankingAdjustment, HistoricalFinancialComponent.AuthorisedAdjustment),
        FineractLoanTransaction.CreditBalanceRefund or FineractLoanTransaction.Refund or FineractLoanTransaction.RefundForActiveLoan =>
            (HistoricalSourceType.CoreBankingRefund, HistoricalFinancialComponent.UnappliedCash),
        _ => (HistoricalSourceType.CoreBankingOther, HistoricalFinancialComponent.Other),
    };

    private static HistoricalFinancialComponent ComponentOf(string recordType) => recordType switch
    {
        HistoricalEvidenceRecordTypes.SupplierPayment or HistoricalEvidenceRecordTypes.FinancingPayment or HistoricalEvidenceRecordTypes.Tranche =>
            HistoricalFinancialComponent.SupplierFinancing,
        HistoricalEvidenceRecordTypes.Repayment => HistoricalFinancialComponent.PrincipalRepayment,
        HistoricalEvidenceRecordTypes.Disbursement => HistoricalFinancialComponent.DrawnPrincipal,
        _ => HistoricalFinancialComponent.ProgrammeHistory,
    };

    /// <summary>Core banking's goodwill credit (LoanTransactionType 23).</summary>
    public const int GoodwillCredit = 23;

    private static FineractLoanTransaction? Find(string? reference, Dictionary<string, FineractLoanTransaction> map) =>
        string.IsNullOrWhiteSpace(reference) ? null : map.GetValueOrDefault(reference.Trim());

    /// <summary>Two identifiers agree when either is missing (the evidence did not say), or they are equal ignoring case and
    /// spaces at the ends; with <paramref name="required"/>, both must be present.</summary>
    private static bool Same(string? a, string? b, bool required = false)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return !required;
        return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static DateOnly Day(DateTime d) => DateOnly.FromDateTime(d);
    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);
    public static string Money(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
}
