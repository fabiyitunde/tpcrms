using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Grain;

// ── The portal's message (CRMS-LR-007 API-GMP) ──────────────────────────────────────────────────────

/// <summary>
/// One allocation of a GMP batch, as the RH-SHF portal approved it (its GMPSettlementAllocation, BR-GMP-007-01). Send one
/// message per allocation and per change, with <c>revision</c> counting up from 1: the same allocation id and revision
/// again is answered as the first time, never processed twice. Quantities are metric tonnes with up to three decimals;
/// money is naira with up to two.
/// </summary>
/// <param name="AllocationId">The portal's allocation id (for example GSA-2026-00012). The CRMS's key for everything that follows, and the
/// externalId core banking holds on the repayment.</param>
/// <param name="Revision">1 for the first message about the allocation, then 2, 3, ... for each change (a hold, a release, a cancellation).</param>
/// <param name="Classification">DEBT_OFFSET (B), ORDINARY_SALE (A), UNCLASSIFIED (C), RECONCILIATION_HOLD (D) or CANCELLED (E).</param>
/// <param name="Programme">RHSHF.</param>
/// <param name="FacId">The FAC whose grain it is.</param>
/// <param name="CaseReference">For DEBT_OFFSET: the credit-profile reference of the loan to repay.</param>
/// <param name="Cycle">For DEBT_OFFSET: the review cycle of that loan; the latest when not given.</param>
/// <param name="FacilityReference">Optional: the CRMS facility reference the portal holds for the loan; refused if it is not that loan's.</param>
/// <param name="Batch">The GMP batch and its accepted quantity.</param>
/// <param name="WarehouseReceipt">The e-WR the batch's quantity was reconciled to, when there is one.</param>
/// <param name="QuantityMt">The tonnes this allocation settles.</param>
/// <param name="Valuation">The approved valuation of those tonnes. Required for DEBT_OFFSET.</param>
/// <param name="Approvals">The portal's maker and checker for the allocation. Two different people.</param>
/// <param name="SettlementStatus">For ORDINARY_SALE: PENDING or CONFIRMED (paid).</param>
/// <param name="SettlementReference">For ORDINARY_SALE: the FAC settlement's reference.</param>
/// <param name="Reason">Why, in words: required for RECONCILIATION_HOLD and CANCELLED.</param>
/// <param name="CorrelationId">Optional: the portal's own trace id, kept on everything this message causes.</param>
public sealed record GrainAllocationIntakeRequest(
    string? AllocationId,
    int? Revision,
    string? Classification,
    string? Programme,
    string? FacId,
    string? CaseReference = null,
    int? Cycle = null,
    string? FacilityReference = null,
    GrainBatchFactsDto? Batch = null,
    GrainReceiptFactsDto? WarehouseReceipt = null,
    decimal? QuantityMt = null,
    GrainValuationDto? Valuation = null,
    GrainPortalApprovalsDto? Approvals = null,
    string? SettlementStatus = null,
    string? SettlementReference = null,
    string? Reason = null,
    string? CorrelationId = null);

/// <param name="BatchReference">The GMP batch number.</param>
/// <param name="AcceptedQuantityMt">Qₐ: the batch's accepted, reconciled quantity.</param>
/// <param name="AcceptanceConfirmed">True once QC acceptance is signed off. An allocation of an unaccepted batch is refused.</param>
public sealed record GrainBatchFactsDto(
    string? BatchReference,
    string? Commodity = null,
    string? Season = null,
    decimal? AcceptedQuantityMt = null,
    bool? AcceptanceConfirmed = null,
    string? QcReference = null);

/// <param name="Operator">The exchange (for example AFEX or NCX).</param>
/// <param name="EwrNumber">The exchange's receipt number. With the operator, the key of the economic quantity.</param>
public sealed record GrainReceiptFactsDto(string? Operator, string? EwrNumber, decimal? QuantityMt = null);

/// <param name="ValuePerMt">P: the approved unit value.</param>
/// <param name="GrossValue">V = Q × P (a pro-rata share may differ from it by rounding only).</param>
/// <param name="Deductions">D: authorised deductions.</param>
/// <param name="NetValue">N = V − D: for DEBT_OFFSET, the authorised offset amount. The CRMS never values grain.</param>
/// <param name="PriceApproved">False holds a DEBT_OFFSET until a message with an approved price.</param>
public sealed record GrainValuationDto(
    decimal? ValuePerMt,
    decimal? GrossValue,
    decimal? Deductions,
    decimal? NetValue,
    string? Currency = "NGN",
    string? PriceReference = null,
    bool? PriceApproved = null,
    string? ValuationVersion = null);

public sealed record GrainPortalApprovalsDto(
    string? MakerId,
    string? MakerName = null,
    DateTime? MakerAt = null,
    string? CheckerId = null,
    string? CheckerName = null,
    DateTime? CheckerAt = null);

/// <summary>
/// The CRMS's answer about one allocation. <c>outcome</c> is ACCEPTED (its tonnes are claimed and, for an offset, the
/// amount the loan can take is reserved), HELD (claimed, nothing reserved or posted, see <c>reasonCode</c>) or REJECTED
/// (nothing claimed, reserved or posted). <c>confirmed</c> is true only once core banking holds the repayment and the
/// CRMS reconciled it; until then the loan's balance is unchanged. An offset worth more than the loan can take is cut:
/// <c>appliedQuantityMt</c> and <c>appliedAmount</c> go to the loan and <c>heldQuantityMt</c> and <c>heldAmount</c> are
/// held, never credited (M2). <c>maximumAmount</c> is the most the loan could take when it was checked.
/// </summary>
public sealed record GrainAllocationAnswerDto(
    string AllocationId,
    int Revision,
    string CrmsReference,
    string Outcome,
    string Status,
    string Classification,
    string? ReasonCode,
    string? Message,
    decimal RequestedQuantityMt,
    decimal AppliedQuantityMt,
    decimal HeldQuantityMt,
    decimal NetValue,
    decimal AppliedAmount,
    decimal HeldAmount,
    decimal? MaximumAmount,
    decimal? OutstandingAtCheck,
    DateTime? CheckedAt,
    string? FacilityReference,
    string? PostingReference,
    string? CbsReference,
    decimal? ConfirmedAmount,
    bool Confirmed,
    bool Replayed,
    DateTime At);

/// <summary>
/// A batch as the CRMS knows it from the allocations it was sent (WF-G, GMP-024): the accepted quantity and how it is
/// split. <c>acceptedMt = cashMt + offsetMt + heldMt + unallocatedMt</c> always. Values are the allocations' own; the
/// confirmed offset is what core banking applied.
/// </summary>
public sealed record GrainBatchReconciliationDto(
    string BatchReference,
    string EconomicQuantityKey,
    string? ExchangeOperator,
    string? WarehouseReceiptNumber,
    string FacId,
    string Programme,
    decimal AcceptedMt,
    decimal CashMt,
    decimal OffsetMt,
    decimal HeldMt,
    decimal UnallocatedMt,
    decimal ConfirmedOffsetMt,
    decimal ConfirmedOffsetAmount,
    decimal CashSettledMt,
    decimal ReservedOffsetAmount,
    bool Balanced,
    IReadOnlyList<string> Differences,
    IReadOnlyList<GrainAllocationAnswerDto> Allocations,
    DateTime AsOf);

/// <summary>What one intake did, for the API to turn into its answer.</summary>
public enum GrainIntakeKind
{
    Answered,
    Invalid,
    Conflict,
    NotEnabled,
    Busy,
}

public sealed record GrainIntakeResult(GrainIntakeKind Kind, GrainAllocationAnswerDto? Answer, IReadOnlyList<string> Errors)
{
    public static GrainIntakeResult Ok(GrainAllocationAnswerDto a) => new(GrainIntakeKind.Answered, a, []);
    public static GrainIntakeResult Bad(IReadOnlyList<string> errors) => new(GrainIntakeKind.Invalid, null, errors);
    public static GrainIntakeResult Clash(string message) => new(GrainIntakeKind.Conflict, null, [message]);
    public static GrainIntakeResult Off() => new(GrainIntakeKind.NotEnabled, null, ["Grain repayments are not enabled for this programme yet."]);
    public static GrainIntakeResult TryLater() => new(GrainIntakeKind.Busy, null, ["The allocation could not be recorded just now; send the same message again."]);
}

// ── Vocabulary, validation and the payload fingerprint ─────────────────────────────────────────────

public static class GrainVocabulary
{
    public static string Upper(string name) => Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", "_$1").ToUpperInvariant();

    public static GmpSettlementRoute? Route(string? classification) => classification?.Trim().ToUpperInvariant() switch
    {
        "DEBT_OFFSET" or "LOAN_REPAYMENT" or "B" => GmpSettlementRoute.DebtOffset,
        "ORDINARY_SALE" or "A" => GmpSettlementRoute.OrdinarySale,
        "UNCLASSIFIED" or "C" => GmpSettlementRoute.Unclassified,
        "RECONCILIATION_HOLD" or "D" => GmpSettlementRoute.ReconciliationHold,
        "CANCELLED" or "REVERSED" or "E" => GmpSettlementRoute.CancelledOrReversed,
        _ => null,
    };

    public static string Classification(GmpSettlementRoute route) => route switch
    {
        GmpSettlementRoute.DebtOffset => "DEBT_OFFSET",
        GmpSettlementRoute.OrdinarySale => "ORDINARY_SALE",
        GmpSettlementRoute.Unclassified => "UNCLASSIFIED",
        GmpSettlementRoute.ReconciliationHold => "RECONCILIATION_HOLD",
        _ => "CANCELLED",
    };

    public static string Outcome(GrainAllocation a) => a.Status switch
    {
        GrainAllocationStatus.Refused or GrainAllocationStatus.PostingRejected => "REJECTED",
        GrainAllocationStatus.Held or GrainAllocationStatus.PostingUnknown or GrainAllocationStatus.ReversalRequested => "HELD",
        _ when a.HoldReason != GrainHoldReason.None => "HELD",
        _ => "ACCEPTED",
    };

    public static string? ReasonCode(GrainAllocation a) =>
        a.RefusalCode != GrainRefusalCode.None ? Upper(a.RefusalCode.ToString())
        : a.HoldReason != GrainHoldReason.None ? Upper(a.HoldReason.ToString())
        : a.Status == GrainAllocationStatus.PostingUnknown ? "UNKNOWN_POSTING_OUTCOME"
        : a.HeldQuantityMt > 0 && a.Status is not (GrainAllocationStatus.Refused or GrainAllocationStatus.Cancelled) ? "EXCESS_HELD"
        : null;

    public static GrainAllocationAnswerDto Answer(GrainAllocation a, int revision, bool replayed, DateTime at) => new(
        a.PortalAllocationId, revision, a.Reference, Outcome(a), Upper(a.Status.ToString()), Classification(a.Route), ReasonCode(a),
        a.StatusReason, a.RequestedQuantityMt, a.AppliedQuantityMt, a.HeldQuantityMt, a.NetValue, a.AppliedAmount, a.HeldAmount,
        a.MaximumAmountAtCheck, a.OutstandingAtCheck, a.CapCheckedAt, a.FacilityReference, a.PostingReference, a.CbsTransactionReference,
        a.ConfirmedAmount, a.Status == GrainAllocationStatus.Reconciled, replayed, at);

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The fingerprint of a message: the same content always gives the same hash, whatever its formatting.</summary>
    public static string Fingerprint(GrainAllocationIntakeRequest r) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r, Json)))).ToLowerInvariant();
}

public static class GrainIntakeValidation
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9._:/-]*$", RegexOptions.Compiled);

    /// <summary>The message's schema (CRMS-LR-007 API-GMP): every problem, in words. An invalid message is not stored.</summary>
    public static List<string> Check(GrainAllocationIntakeRequest r)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(r.AllocationId)) e.Add("allocationId is required.");
        else if (r.AllocationId.Trim().Length > GrainAllocation.MaxPortalIdLength) e.Add($"allocationId is longer than {GrainAllocation.MaxPortalIdLength} characters.");
        else if (!IdPattern.IsMatch(r.AllocationId.Trim())) e.Add("allocationId may hold only letters, digits and . _ : / -.");
        if (r.Revision is null) e.Add("revision is required.");
        else if (r.Revision < 1) e.Add("revision starts at 1.");
        var route = GrainVocabulary.Route(r.Classification);
        if (route is null) e.Add("classification is DEBT_OFFSET, ORDINARY_SALE, UNCLASSIFIED, RECONCILIATION_HOLD or CANCELLED.");
        if (string.IsNullOrWhiteSpace(r.Programme)) e.Add("programme is required.");
        if (string.IsNullOrWhiteSpace(r.FacId)) e.Add("facId is required.");
        else if (r.FacId.Trim().Length > 100) e.Add("facId is longer than 100 characters.");
        Length(e, r.CaseReference, 100, "caseReference");
        Length(e, r.FacilityReference, 100, "facilityReference");
        Length(e, r.Reason, 1000, "reason");
        Length(e, r.CorrelationId, 64, "correlationId");
        Length(e, r.SettlementReference, 80, "settlementReference");
        if (r.Cycle is < 1) e.Add("cycle starts at 1.");

        if (route is GmpSettlementRoute.CancelledOrReversed or GmpSettlementRoute.ReconciliationHold && string.IsNullOrWhiteSpace(r.Reason))
            e.Add("reason is required to hold or cancel an allocation.");
        if (route is GmpSettlementRoute.CancelledOrReversed)
            return e;

        if (r.Batch is null || string.IsNullOrWhiteSpace(r.Batch.BatchReference)) e.Add("batch.batchReference is required.");
        else
        {
            Length(e, r.Batch.BatchReference, 80, "batch.batchReference");
            Length(e, r.Batch.Commodity, 60, "batch.commodity");
            Length(e, r.Batch.Season, 40, "batch.season");
            Length(e, r.Batch.QcReference, 80, "batch.qcReference");
            if (r.Batch.AcceptedQuantityMt is not > 0) e.Add("batch.acceptedQuantityMt must be more than zero.");
            else Tonnes(e, r.Batch.AcceptedQuantityMt.Value, "batch.acceptedQuantityMt");
            if (r.Batch.AcceptanceConfirmed is null) e.Add("batch.acceptanceConfirmed is required.");
        }
        if (r.WarehouseReceipt is { } w)
        {
            if (string.IsNullOrWhiteSpace(w.Operator) || string.IsNullOrWhiteSpace(w.EwrNumber))
                e.Add("warehouseReceipt needs both operator and ewrNumber.");
            Length(e, w.Operator, 40, "warehouseReceipt.operator");
            Length(e, w.EwrNumber, 80, "warehouseReceipt.ewrNumber");
            if (w.QuantityMt is { } wq) Tonnes(e, wq, "warehouseReceipt.quantityMt");
        }
        if (r.QuantityMt is not > 0) e.Add("quantityMt must be more than zero.");
        else
        {
            Tonnes(e, r.QuantityMt.Value, "quantityMt");
            if (r.Batch?.AcceptedQuantityMt is { } acc && r.QuantityMt > acc) e.Add("quantityMt is more than the batch's accepted quantity.");
        }

        if (route == GmpSettlementRoute.DebtOffset)
        {
            if (string.IsNullOrWhiteSpace(r.CaseReference)) e.Add("caseReference is required for a debt offset.");
            if (r.Approvals is null || string.IsNullOrWhiteSpace(r.Approvals.MakerId) || string.IsNullOrWhiteSpace(r.Approvals.CheckerId))
                e.Add("approvals.makerId and approvals.checkerId are required for a debt offset.");
            if (r.Valuation is null) e.Add("valuation is required for a debt offset.");
            else Valuation(e, r.Valuation, r.QuantityMt);
        }
        else if (r.Valuation is not null)
            Valuation(e, r.Valuation, r.QuantityMt, offset: false);

        if (route == GmpSettlementRoute.OrdinarySale && r.SettlementStatus is { } s && s.Trim().ToUpperInvariant() is not ("PENDING" or "CONFIRMED"))
            e.Add("settlementStatus is PENDING or CONFIRMED.");
        return e;
    }

    private static void Valuation(List<string> e, GrainValuationDto v, decimal? q, bool offset = true)
    {
        if (v.ValuePerMt is not > 0) e.Add("valuation.valuePerMt must be more than zero.");
        else Money(e, v.ValuePerMt.Value, "valuation.valuePerMt");
        if (v.GrossValue is not >= 0) e.Add("valuation.grossValue is required and not negative.");
        else Money(e, v.GrossValue.Value, "valuation.grossValue");
        if (v.Deductions is < 0) e.Add("valuation.deductions cannot be negative.");
        else if (v.Deductions is { } d) Money(e, d, "valuation.deductions");
        if (offset && v.NetValue is not > 0) e.Add("valuation.netValue must be more than zero for a debt offset.");
        else if (v.NetValue is { } n) Money(e, n, "valuation.netValue");
        if (string.IsNullOrWhiteSpace(v.Currency) || v.Currency.Trim().Length != 3) e.Add("valuation.currency is a three-letter code.");
        Length(e, v.PriceReference, 80, "valuation.priceReference");
        Length(e, v.ValuationVersion, 40, "valuation.valuationVersion");
        if (offset && v.PriceApproved is null) e.Add("valuation.priceApproved is required for a debt offset.");
        // N = V − D, exactly.
        if (v.GrossValue is { } g && v.NetValue is { } net && net != g - (v.Deductions ?? 0m))
            e.Add($"valuation.netValue {net:0.00} is not grossValue less deductions ({g - (v.Deductions ?? 0m):0.00}).");
        // V = Q × P, allowing the rounding of a pro-rata share: half a kobo per tonne, and a kobo.
        if (q is { } qty && v.ValuePerMt is { } p && v.GrossValue is { } gv)
        {
            var tolerance = 0.005m * qty + 0.01m;
            if (Math.Abs(gv - qty * p) > tolerance)
                e.Add($"valuation.grossValue {gv:0.00} is not quantityMt × valuePerMt ({qty * p:0.00}).");
        }
    }

    private static void Length(List<string> e, string? value, int max, string name)
    {
        if (value is not null && value.Trim().Length > max) e.Add($"{name} is longer than {max} characters.");
    }

    private static void Tonnes(List<string> e, decimal value, string name)
    {
        if (decimal.Round(value, 3) != value) e.Add($"{name} has at most three decimal places.");
        if (value > 1_000_000m) e.Add($"{name} is more than a million tonnes.");
    }

    private static void Money(List<string> e, decimal value, string name)
    {
        if (decimal.Round(value, 2) != value) e.Add($"{name} has at most two decimal places.");
        if (value > 1_000_000_000_000m) e.Add($"{name} is too large.");
    }

    /// <summary>The facts the CRMS keeps, from a message already found valid.</summary>
    public static GrainAllocationFacts Facts(GrainAllocationIntakeRequest r, string correlationId)
    {
        var route = GrainVocabulary.Route(r.Classification)!.Value;
        var v = r.Valuation;
        return new GrainAllocationFacts(
            r.AllocationId!.Trim(), route, SwitchProgrammes.Canonical(r.Programme) ?? r.Programme!.Trim(), r.FacId!.Trim(),
            r.CaseReference?.Trim(), r.Cycle, r.FacilityReference?.Trim(), r.Batch?.BatchReference?.Trim() ?? "",
            r.WarehouseReceipt?.Operator?.Trim(), r.WarehouseReceipt?.EwrNumber?.Trim(), r.Batch?.Commodity, r.Batch?.Season,
            r.Batch?.AcceptedQuantityMt ?? 0m, r.Batch?.AcceptanceConfirmed ?? false, r.Batch?.QcReference, r.QuantityMt ?? 0m,
            v?.ValuePerMt ?? 0m, v?.GrossValue ?? 0m, v?.Deductions ?? 0m, v?.NetValue ?? 0m, (v?.Currency ?? "NGN").Trim().ToUpperInvariant(),
            v?.PriceReference, v?.PriceApproved ?? false, v?.ValuationVersion, r.Approvals?.MakerId, r.Approvals?.MakerName,
            r.Approvals?.CheckerId, r.Approvals?.CheckerName, r.Approvals?.CheckerAt, r.SettlementStatus, r.SettlementReference, r.Reason,
            correlationId);
    }

    public static string Tonnes(decimal mt) => mt.ToString("N3", CultureInfo.InvariantCulture);
}
