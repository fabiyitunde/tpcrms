using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>Where a facility sits and who its legal borrower is, as the snapshot records them (§4, §10).</summary>
public sealed record PortfolioAttribution(
    string Programme,
    string? Season,
    string? State,
    string? Lga,
    string? Region,
    Guid? BranchId,
    string? BranchName,
    string? Commodity,
    /// <summary>The legal borrower basis: the booked FAC (RH-SHF), the ESP (NAPEIFP), the cooperative or member (CPF) or the
    /// company or person (corporate, NAMP). Never a farmer inferred from a cooperative's membership.</summary>
    string LegalBorrowerBasis,
    decimal? ContingentUnassigned,
    Guid? RecoveryOfficerUserId = null,
    string? RecoveryOfficerName = null);

/// <summary>The policy a snapshot applied, fixed in the snapshot so a replay applies the same (P-SNAP).</summary>
public sealed record PortfolioPolicy(
    IReadOnlyList<PortfolioArrearsBand> Bands,
    IReadOnlyList<int> ParThresholds,
    int GraceDays,
    PortfolioDueDateRule DueDateRule,
    int FreshnessHours,
    string GeographyBasis,
    string ParEligibility,
    string Versions)
{
    public static readonly PortfolioPolicy Default = new(PortfolioArrears.Default, [1, 30, 60, 90], 0, PortfolioDueDateRule.Calendar, 24,
        PortfolioPolicyValues.FacRegisteredState, PortfolioPolicyValues.DrawnWithOutstandingPrincipal, "defaults");
}

public static class PortfolioPolicyValues
{
    public const string FacRegisteredState = "FacRegisteredState";
    public const string PortalFeedState = "PortalFeedState";
    public const string DrawnWithOutstandingPrincipal = "DrawnWithOutstandingPrincipal";
}

/// <summary>Everything one facility's row is built from: the facility record, core banking's latest balance as the CRMS holds it
/// (LR-005), where the facility sits, and whether a historical opening position is certified.</summary>
public sealed record PortfolioRiskInput(
    PortfolioFacilityFacts Facility,
    LoanBalanceProjection? Projection,
    IReadOnlyList<PortfolioInstalment> Schedule,
    PortfolioAttribution Attribution,
    PortfolioOpeningStatus Opening);

/// <summary>
/// One facility's exposure, arrears and risk on one as-of date (CRMS-LR-017 §13 FacilityRiskSnapshot, EXP-001..008). Append-only:
/// one row per facility per as-of date and restatement, which the database holds with a unique index. Every money figure is core
/// banking's, from the balance the CRMS last read; a figure core banking could not give is null, never zero.
/// </summary>
public class FacilityRiskSnapshot
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PortfolioSnapshotId { get; private set; }
    public DateOnly AsOfDate { get; private set; }
    public int RestatementVersion { get; private set; }

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public FacilityTrack Track { get; private set; }
    public string Programme { get; private set; } = string.Empty;
    public string? ProductCode { get; private set; }
    public string? Season { get; private set; }
    public string? State { get; private set; }
    public string? Lga { get; private set; }
    public string? Region { get; private set; }
    public Guid? BranchId { get; private set; }
    public string? BranchName { get; private set; }
    public string? Commodity { get; private set; }
    public string? BorrowerPartyId { get; private set; }
    public string BorrowerName { get; private set; } = string.Empty;
    public FacilityBorrowerType BorrowerType { get; private set; }
    public string LegalBorrowerBasis { get; private set; } = string.Empty;
    public string Currency { get; private set; } = "NGN";
    public CreditFacilityStatus FacilityStatus { get; private set; }
    /// <summary>What the CRMS's facility record held as drawn when the row was taken: with the status, what decides whether it counts as drawn.</summary>
    public decimal? RecordedDrawnPrincipal { get; private set; }
    public PortfolioExposureStatus ExposureStatus { get; private set; }
    public PortfolioOpeningStatus OpeningStatus { get; private set; }

    /// <summary>EXP-001.</summary>
    public decimal ApprovedLimit { get; private set; }
    /// <summary>EXP-002: core banking's principal disbursed, adjusted by its principal movements.</summary>
    public decimal? DrawnPrincipal { get; private set; }
    /// <summary>EXP-004: the limit not yet drawn, while the facility can still draw.</summary>
    public decimal? UndrawnCommitment { get; private set; }
    /// <summary>EXP-003.</summary>
    public decimal? OutstandingPrincipal { get; private set; }
    /// <summary>Interest posted to instalments already due and unpaid. Interest accrued and not yet due is not an obligation yet.</summary>
    public decimal? InterestOutstanding { get; private set; }
    /// <summary>Fees and penalties core banking holds on the loan, unpaid.</summary>
    public decimal? ChargesOutstanding { get; private set; }
    /// <summary>EXP-005: outstanding principal + posted unpaid interest + unpaid charges.</summary>
    public decimal? TotalObligation { get; private set; }
    /// <summary>EXP-006.</summary>
    public decimal? AmountDue { get; private set; }
    /// <summary>EXP-007.</summary>
    public decimal? AmountOverdue { get; private set; }
    /// <summary>EXP-008: programme financing approved but not assigned, from the portal's feed. Never exposure.</summary>
    public decimal? ContingentUnassigned { get; private set; }

    public int? DaysPastDue { get; private set; }
    public string? ArrearsBucket { get; private set; }
    /// <summary>The ageing band's label. BOA has not approved a regulatory classification (§6): none is invented here.</summary>
    public string? RiskClassification { get; private set; }
    public bool InGrace { get; private set; }
    public DateOnly? OldestUnpaidDueDate { get; private set; }
    public DateOnly? EffectiveDueDate { get; private set; }
    public DateOnly? NextDueDate { get; private set; }
    public decimal? NextDueAmount { get; private set; }
    public DateOnly? MaturityDate { get; private set; }

    public long? CbsLoanId { get; private set; }
    public Guid? ProjectionId { get; private set; }
    public int? ProjectionVersion { get; private set; }
    /// <summary>When core banking last confirmed the figures this row is built on.</summary>
    public DateTime? ProjectionAsOf { get; private set; }
    public ServicingReconciliationStatus? SourceReconciliationStatus { get; private set; }
    public int OpenExceptionCount { get; private set; }
    public long? LastCbsTransactionId { get; private set; }
    /// <summary>The figures were older than the freshness limit when the snapshot was taken (PORT-024).</summary>
    public bool IsStale { get; private set; }
    /// <summary>SHA-256 of the row's figures: what a replay compares (PORT-028).</summary>
    public string RowHash { get; private set; } = string.Empty;

    private FacilityRiskSnapshot() { }

    public bool InTotals => ExposureStatus is PortfolioExposureStatus.Included or PortfolioExposureStatus.NotDrawn or PortfolioExposureStatus.Closed;

    /// <summary>In the PAR denominator: drawn, with principal outstanding, and figures from core banking (decision P3 default).</summary>
    public bool ParEligible => ExposureStatus == PortfolioExposureStatus.Included && OutstandingPrincipal > 0;

    public static FacilityRiskSnapshot Build(Guid snapshotId, DateOnly asOf, int restatementVersion, DateTime extractedAt,
        PortfolioRiskInput input, PortfolioPolicy policy)
    {
        var f = input.Facility;
        var p = input.Projection;
        var a = input.Attribution;
        var row = new FacilityRiskSnapshot
        {
            PortfolioSnapshotId = snapshotId,
            AsOfDate = asOf,
            RestatementVersion = restatementVersion,
            FacilityId = f.Id,
            FacilityReference = f.FacilityReference,
            Track = f.Track,
            Programme = a.Programme,
            ProductCode = f.ProductCode,
            Season = a.Season,
            State = a.State,
            Lga = a.Lga,
            Region = a.Region,
            BranchId = a.BranchId,
            BranchName = a.BranchName,
            Commodity = a.Commodity,
            BorrowerPartyId = f.BorrowerPartyId,
            BorrowerName = f.BorrowerPartyName,
            RecordedDrawnPrincipal = f.DrawnPrincipal,
            BorrowerType = f.BorrowerType,
            LegalBorrowerBasis = a.LegalBorrowerBasis,
            Currency = p?.IsAvailable == true && !string.IsNullOrWhiteSpace(p.Currency) ? p.Currency : f.Currency,
            FacilityStatus = f.Status,
            OpeningStatus = input.Opening,
            ApprovedLimit = f.FacilityLimit,
            ContingentUnassigned = a.ContingentUnassigned,
            CbsLoanId = f.CbsLoanId,
            ProjectionId = p?.Id,
            ProjectionVersion = p?.ProjectionVersion,
            ProjectionAsOf = p?.AsOf,
            SourceReconciliationStatus = p?.ReconciliationStatus,
            OpenExceptionCount = p?.OpenExceptionCount ?? 0,
            LastCbsTransactionId = p?.LastCbsTransactionId,
        };

        var drawnInCrms = (f.DrawnPrincipal ?? 0m) > 0;
        if (input.Opening == PortfolioOpeningStatus.Uncertified)
        {
            row.ExposureStatus = PortfolioExposureStatus.HeldUncertified;
        }
        else if (!drawnInCrms && f.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid or CreditFacilityStatus.Settled)
                 && (p is null || !p.IsAvailable || (p.DrawnPrincipal ?? 0m) == 0m))
        {
            // Approved or booked, nothing disbursed (PORT-003): an approved limit and an undrawn commitment, never drawn principal.
            row.ExposureStatus = PortfolioExposureStatus.NotDrawn;
            row.DrawnPrincipal = 0m;
            row.OutstandingPrincipal = 0m;
            row.InterestOutstanding = 0m;
            row.ChargesOutstanding = 0m;
            row.TotalObligation = 0m;
            row.AmountDue = 0m;
            row.AmountOverdue = 0m;
            row.UndrawnCommitment = f.FacilityLimit;
            row.DaysPastDue = 0;
        }
        else if (p is null || !p.IsAvailable)
        {
            row.ExposureStatus = PortfolioExposureStatus.Unavailable;
        }
        else
        {
            row.ExposureStatus = f.Status == CreditFacilityStatus.Settled ? PortfolioExposureStatus.Closed : PortfolioExposureStatus.Included;
            row.DrawnPrincipal = p.DrawnPrincipal;
            row.OutstandingPrincipal = p.OutstandingPrincipal;
            row.InterestOutstanding = p.PostedUnpaidInterest ?? p.OutstandingInterest;
            row.ChargesOutstanding = p.OutstandingFees is null && p.OutstandingPenalties is null
                ? null : (p.OutstandingFees ?? 0m) + (p.OutstandingPenalties ?? 0m);
            row.TotalObligation = p.OutstandingPrincipal is { } op
                ? op + (row.InterestOutstanding ?? 0m) + (row.ChargesOutstanding ?? 0m) : null;
            // Undrawn only while the facility can still draw: a settled loan commits nothing more.
            row.UndrawnCommitment = row.ExposureStatus == PortfolioExposureStatus.Closed || p.DrawnPrincipal is null
                ? 0m : Math.Max(0m, f.FacilityLimit - p.DrawnPrincipal.Value);
            row.NextDueDate = p.NextDueDate;
            row.NextDueAmount = p.NextDueAmount;
            row.MaturityDate = p.MaturityDate;

            if (input.Schedule.Count > 0)
            {
                var arrears = PortfolioArrears.Assess(input.Schedule, asOf, policy.GraceDays, policy.DueDateRule);
                row.AmountDue = arrears.AmountDue;
                row.AmountOverdue = arrears.AmountOverdue;
                row.DaysPastDue = arrears.DaysPastDue;
                row.InGrace = arrears.InGrace;
                row.OldestUnpaidDueDate = arrears.OldestUnpaidDueDate;
                row.EffectiveDueDate = arrears.EffectiveDueDate;
            }
            else
            {
                // No schedule held: core banking's own due and overdue figures and its days in arrears stand.
                row.AmountDue = p.DueNow;
                row.AmountOverdue = p.Overdue;
                row.DaysPastDue = p.DaysInArrears;
            }
            row.IsStale = (extractedAt - p.AsOf).TotalHours > Math.Max(1, policy.FreshnessHours);
        }

        if (row.DaysPastDue is { } dpd)
        {
            var band = PortfolioArrears.BandFor(dpd, policy.Bands);
            row.ArrearsBucket = band.Code;
            row.RiskClassification = band.Label;
        }
        row.RowHash = row.ComputeHash();
        return row;
    }

    /// <summary>The figures and attribution only; when the row was read does not count, so a replay of the same inputs gives the same hash.</summary>
    public string ComputeHash()
    {
        static string M(decimal? v) => v?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-";
        var text = string.Join("|",
            FacilityId, Programme, ProductCode, Season, State, Lga, Region, BranchId, Commodity, BorrowerPartyId, BorrowerName, LegalBorrowerBasis,
            Currency, FacilityStatus, M(RecordedDrawnPrincipal), ExposureStatus, OpeningStatus, M(ApprovedLimit), M(DrawnPrincipal), M(UndrawnCommitment),
            M(OutstandingPrincipal), M(InterestOutstanding), M(ChargesOutstanding), M(TotalObligation), M(AmountDue), M(AmountOverdue),
            M(ContingentUnassigned), DaysPastDue, ArrearsBucket, InGrace, OldestUnpaidDueDate, EffectiveDueDate, NextDueDate, M(NextDueAmount),
            ProjectionId, ProjectionVersion, SourceReconciliationStatus, OpenExceptionCount);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }
}

/// <summary>What a snapshot reads from the facility record: kept on the row, so a replay rebuilds from the same facts even after the
/// facility has moved on.</summary>
public sealed record PortfolioFacilityFacts(
    Guid Id,
    string FacilityReference,
    FacilityTrack Track,
    string? ProductCode,
    string? BorrowerPartyId,
    string BorrowerPartyName,
    FacilityBorrowerType BorrowerType,
    string Currency,
    CreditFacilityStatus Status,
    decimal FacilityLimit,
    decimal? DrawnPrincipal,
    long? CbsLoanId)
{
    public static PortfolioFacilityFacts Of(CreditFacility f) => new(f.Id, f.FacilityReference, f.Track, f.ProductCode, f.BorrowerPartyId,
        f.BorrowerPartyName, f.BorrowerType, f.Currency, f.Status, f.FacilityLimit, f.DrawnPrincipal, f.CbsLoanId);

    public static PortfolioFacilityFacts Of(FacilityRiskSnapshot r) => new(r.FacilityId, r.FacilityReference, r.Track, r.ProductCode, r.BorrowerPartyId,
        r.BorrowerName, r.BorrowerType, r.Currency, r.FacilityStatus, r.ApprovedLimit, r.RecordedDrawnPrincipal, r.CbsLoanId);
}
