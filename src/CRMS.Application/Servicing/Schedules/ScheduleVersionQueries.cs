using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

// CRMS-LR-004 API-REQ: preview (never activates), active, versions, detail, and an explicit read of core
// banking's schedule ("generate"), plus the audit replay (AM-030). Reads are by facility: a version is only
// ever served with its own facility, so one programme's or borrower's schedule never answers for another's.

public record ScheduleVersionSummaryDto(
    Guid Id,
    Guid FacilityId,
    string FacilityReference,
    int VersionNumber,
    string Status,
    string Source,
    string Reason,
    DateTime AsOf,
    DateTime RecordedAt,
    DateTime? ActivatedAt,
    DateTime? SupersededAt,
    string BorrowerPartyName,
    string Currency,
    decimal PrincipalBasis,
    decimal TotalPrincipal,
    decimal TotalInterest,
    decimal TotalFees,
    decimal TotalPenalties,
    decimal TotalDue,
    int InstalmentCount,
    DateOnly? FirstDueDate,
    DateOnly? MaturityDate,
    int? CbsProductId,
    string EngineVersion,
    string Fingerprint,
    bool InvariantsPassed,
    string? InvariantFailures,
    string? HeldReason,
    Guid? AmendmentRequestId,
    long? CbsRescheduleRequestId)
{
    public static ScheduleVersionSummaryDto From(ScheduleVersion v) => new(
        v.Id, v.FacilityId, v.FacilityReference, v.VersionNumber, v.Status.ToString(), v.Source.ToString(), v.Reason, v.AsOf, v.CreatedAt,
        v.ActivatedAt, v.SupersededAt, v.BorrowerPartyName, v.Currency, v.PrincipalBasis, v.TotalPrincipal, v.TotalInterest, v.TotalFees,
        v.TotalPenalties, v.TotalDue, v.InstalmentCount, v.FirstDueDate, v.MaturityDate, v.CbsProductId, v.EngineVersion, v.Fingerprint,
        v.InvariantsPassed, v.InvariantFailures, v.HeldReason, v.AmendmentRequestId, v.CbsRescheduleRequestId);
}

public record ScheduleLineDto(
    int Period,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal OpeningPrincipal,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal PenaltiesDue,
    decimal TotalDue,
    decimal ClosingPrincipal);

public record ScheduleVersionDetailDto(ScheduleVersionSummaryDto Version, IReadOnlyDictionary<string, string?> Terms, IReadOnlyList<ScheduleLineDto> Lines)
{
    public static ScheduleVersionDetailDto From(ScheduleVersion v) => new(
        ScheduleVersionSummaryDto.From(v), ScheduleCaptureBuilder.ReadTerms(v.TermsJson),
        v.Lines.OrderBy(l => l.Period).Select(l => new ScheduleLineDto(l.Period, l.FromDate, l.DueDate, l.OpeningPrincipal, l.PrincipalDue,
            l.InterestDue, l.FeesDue, l.PenaltiesDue, l.TotalDue, l.ClosingPrincipal)).ToList());
}

/// <summary>
/// A schedule worked out before or without booking. Always marked <see cref="Label"/>; never stored, never made
/// active, never a basis for a posting (BR-001, BR-010). FromCoreBanking says whether core banking's calculator
/// produced it or the CRMS's estimate stood in.
/// </summary>
public record SchedulePreviewDto(
    bool Indicative,
    string Label,
    bool FromCoreBanking,
    string Currency,
    decimal Principal,
    decimal TotalInterest,
    decimal TotalFees,
    decimal TotalRepayment,
    IReadOnlyList<ScheduleLineDto> Lines);

/// <summary>AM-030: whether a stored version still matches its fingerprint, and whether core banking's
/// calculator reproduces it from the terms it was recorded with.</summary>
public record ScheduleReplayDto(
    Guid VersionId,
    int VersionNumber,
    bool FingerprintHolds,
    bool? Reproduced,
    string Note,
    IReadOnlyList<string> Differences);

public record GetScheduleVersionsQuery(Guid FacilityId) : IRequest<ApplicationResult<List<ScheduleVersionSummaryDto>>>;
public record GetScheduleVersionQuery(Guid VersionId, Guid? FacilityId = null) : IRequest<ApplicationResult<ScheduleVersionDetailDto>>;
public record GetActiveScheduleVersionQuery(Guid FacilityId) : IRequest<ApplicationResult<ScheduleVersionDetailDto>>;
/// <summary>Reads core banking's schedule now and records it if it changed ("generate"). Idempotent.</summary>
public record CaptureScheduleVersionCommand(Guid FacilityId, Guid UserId, string UserName) : IRequest<ApplicationResult<ScheduleVersionSummaryDto>>;
public record PreviewFacilityScheduleQuery(Guid FacilityId, decimal? Principal = null, int? NumberOfRepayments = null,
    decimal? AnnualInterestRate = null, DateOnly? ExpectedDisbursementDate = null) : IRequest<ApplicationResult<SchedulePreviewDto>>;
public record ReplayScheduleVersionQuery(Guid VersionId) : IRequest<ApplicationResult<ScheduleReplayDto>>;

public static class SchedulePreviewWording
{
    public const string IndicativeLabel = "Indicative / Not booked";
}

public class GetScheduleVersionsHandler : IRequestHandler<GetScheduleVersionsQuery, ApplicationResult<List<ScheduleVersionSummaryDto>>>
{
    private readonly IScheduleVersionRepository _versions;
    public GetScheduleVersionsHandler(IScheduleVersionRepository versions) => _versions = versions;

    public async Task<ApplicationResult<List<ScheduleVersionSummaryDto>>> Handle(GetScheduleVersionsQuery request, CancellationToken ct = default) =>
        ApplicationResult<List<ScheduleVersionSummaryDto>>.Success(
            (await _versions.GetAllAsync(request.FacilityId, ct)).OrderBy(v => v.VersionNumber).Select(ScheduleVersionSummaryDto.From).ToList());
}

public class GetScheduleVersionHandler : IRequestHandler<GetScheduleVersionQuery, ApplicationResult<ScheduleVersionDetailDto>>
{
    private readonly IScheduleVersionRepository _versions;
    public GetScheduleVersionHandler(IScheduleVersionRepository versions) => _versions = versions;

    public async Task<ApplicationResult<ScheduleVersionDetailDto>> Handle(GetScheduleVersionQuery request, CancellationToken ct = default)
    {
        var v = await _versions.GetByIdAsync(request.VersionId, ct);
        if (v is null || (request.FacilityId is { } f && v.FacilityId != f))
            return ApplicationResult<ScheduleVersionDetailDto>.Failure("Schedule version not found.");
        return ApplicationResult<ScheduleVersionDetailDto>.Success(ScheduleVersionDetailDto.From(v));
    }
}

public class GetActiveScheduleVersionHandler : IRequestHandler<GetActiveScheduleVersionQuery, ApplicationResult<ScheduleVersionDetailDto>>
{
    private readonly IScheduleVersionRepository _versions;
    public GetActiveScheduleVersionHandler(IScheduleVersionRepository versions) => _versions = versions;

    public async Task<ApplicationResult<ScheduleVersionDetailDto>> Handle(GetActiveScheduleVersionQuery request, CancellationToken ct = default)
    {
        var v = await _versions.GetActiveAsync(request.FacilityId, ct);
        return v is null
            ? ApplicationResult<ScheduleVersionDetailDto>.Failure("This loan has no active schedule version.")
            : ApplicationResult<ScheduleVersionDetailDto>.Success(ScheduleVersionDetailDto.From(v));
    }
}

public class CaptureScheduleVersionHandler : IRequestHandler<CaptureScheduleVersionCommand, ApplicationResult<ScheduleVersionSummaryDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFineractDirectService _cbs;
    private readonly IScheduleVersionRecorder _recorder;
    private readonly IScheduleVersionRepository _versions;
    private readonly IFinancialSwitches _switches;

    public CaptureScheduleVersionHandler(ICreditFacilityRepository facilities, IFineractDirectService cbs, IScheduleVersionRecorder recorder,
        IScheduleVersionRepository versions, IFinancialSwitches switches)
    {
        _facilities = facilities;
        _cbs = cbs;
        _recorder = recorder;
        _versions = versions;
        _switches = switches;
    }

    public async Task<ApplicationResult<ScheduleVersionSummaryDto>> Handle(CaptureScheduleVersionCommand request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId)
            return ApplicationResult<ScheduleVersionSummaryDto>.Failure("This facility has no loan in core banking, so it has no schedule yet.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return ApplicationResult<ScheduleVersionSummaryDto>.Failure("Schedule versions are not switched on for this loan.");

        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return ApplicationResult<ScheduleVersionSummaryDto>.Failure($"Core banking could not be read: {read.Error}. Nothing was recorded.");
        var captured = await _recorder.CaptureAsync(facility, read.Value,
            new ScheduleCaptureRequest(ScheduleVersionSource.ReadBack, $"Read from core banking at the request of {request.UserName}.",
                $"capture-{Guid.NewGuid():N}", RaiseExceptions: true), ct);
        if (captured.Version is null)
            return ApplicationResult<ScheduleVersionSummaryDto>.Failure(captured.Error ?? "Core banking holds no schedule for this loan yet.");
        if (!await _versions.TrySaveAsync(ct))
            return ApplicationResult<ScheduleVersionSummaryDto>.Failure("The schedule was recorded by someone else at the same moment. Reload to see it.");
        return ApplicationResult<ScheduleVersionSummaryDto>.Success(ScheduleVersionSummaryDto.From(captured.Version));
    }
}

public class PreviewFacilityScheduleHandler : IRequestHandler<PreviewFacilityScheduleQuery, ApplicationResult<SchedulePreviewDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IScheduleVersionRepository _versions;
    private readonly IFineractDirectService _cbs;

    public PreviewFacilityScheduleHandler(ICreditFacilityRepository facilities, IScheduleVersionRepository versions, IFineractDirectService cbs)
    {
        _facilities = facilities;
        _versions = versions;
        _cbs = cbs;
    }

    public async Task<ApplicationResult<SchedulePreviewDto>> Handle(PreviewFacilityScheduleQuery request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility is null)
            return ApplicationResult<SchedulePreviewDto>.Failure("Facility not found.");
        if (request.Principal is <= 0)
            return ApplicationResult<SchedulePreviewDto>.Failure("The principal must be more than zero.");
        if (request.AnnualInterestRate is < 0)
            return ApplicationResult<SchedulePreviewDto>.Failure("A negative interest rate is not allowed.");

        var active = await _versions.GetActiveAsync(facility.Id, ct);
        var terms = active is null ? new Dictionary<string, string?>() : ScheduleCaptureBuilder.ReadTerms(active.TermsJson);
        var principal = request.Principal ?? facility.ApprovedAmount;
        var repayments = request.NumberOfRepayments ?? active?.InstalmentCount ?? 1;
        var rate = request.AnnualInterestRate ?? Dec(terms.GetValueOrDefault("annualInterestRate")) ?? 0m;
        var from = request.ExpectedDisbursementDate ?? facility.DisbursementDate ?? CreditFacility.BankDate(DateTime.UtcNow);

        var preview = await _cbs.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(
            ProductId: facility.CbsProductId ?? 0, ClientId: facility.CbsClientId ?? 0, Principal: principal, TenorMonths: repayments,
            InterestRatePerAnnum: rate, ExpectedDisbursementDate: from.ToDateTime(TimeOnly.MinValue)), ct);
        if (preview.IsFailure)
            return ApplicationResult<SchedulePreviewDto>.Failure(preview.Error);
        return ApplicationResult<SchedulePreviewDto>.Success(SchedulePreviews.From(preview.Value, facility.Currency));
    }

    private static decimal? Dec(string? v) =>
        decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
}

public static class SchedulePreviews
{
    public static SchedulePreviewDto From(ProposedRepaymentSchedule s, string currency)
    {
        var opening = s.TotalPrincipal;
        var lines = new List<ScheduleLineDto>();
        foreach (var i in s.Installments.OrderBy(i => i.PeriodNumber))
        {
            lines.Add(new ScheduleLineDto(i.PeriodNumber, DateOnly.FromDateTime(i.FromDate), DateOnly.FromDateTime(i.DueDate), opening,
                i.PrincipalDue, i.InterestDue, i.FeesDue, 0m, i.TotalDue, i.OutstandingBalance));
            opening = i.OutstandingBalance;
        }
        return new SchedulePreviewDto(true, SchedulePreviewWording.IndicativeLabel, s.FromCoreBanking, currency, s.TotalPrincipal,
            s.TotalInterest, s.TotalFees, s.TotalRepayment, lines);
    }
}

public class ReplayScheduleVersionHandler : IRequestHandler<ReplayScheduleVersionQuery, ApplicationResult<ScheduleReplayDto>>
{
    private readonly IScheduleVersionRepository _versions;
    private readonly IFineractDirectService _cbs;

    public ReplayScheduleVersionHandler(IScheduleVersionRepository versions, IFineractDirectService cbs)
    {
        _versions = versions;
        _cbs = cbs;
    }

    public async Task<ApplicationResult<ScheduleReplayDto>> Handle(ReplayScheduleVersionQuery request, CancellationToken ct = default)
    {
        var v = await _versions.GetByIdAsync(request.VersionId, ct);
        if (v is null)
            return ApplicationResult<ScheduleReplayDto>.Failure("Schedule version not found.");

        var terms = ScheduleCaptureBuilder.ReadTerms(v.TermsJson);
        var holds = v.FingerprintHolds(ScheduleCaptureBuilder.Canonical(terms));
        if (v.Source is ScheduleVersionSource.Reschedule or ScheduleVersionSource.Adoption)
            return ApplicationResult<ScheduleReplayDto>.Success(new ScheduleReplayDto(v.Id, v.VersionNumber, holds, null,
                "A rescheduled schedule is core banking's regeneration from the reschedule date; it is checked by its fingerprint and the " +
                "amendment that produced it, not recalculated from the loan's opening terms.", []));

        var calc = ReplayRequest(terms, v);
        if (calc is null)
            return ApplicationResult<ScheduleReplayDto>.Success(new ScheduleReplayDto(v.Id, v.VersionNumber, holds, null,
                "The recorded terms do not name a product, principal, rate and disbursement date, so core banking cannot be asked to recalculate it.", []));
        var replayed = await _cbs.CalculateRepaymentScheduleAsync(calc, ct);
        if (replayed.IsFailure || !replayed.Value.FromCoreBanking)
            return ApplicationResult<ScheduleReplayDto>.Success(new ScheduleReplayDto(v.Id, v.VersionNumber, holds, null,
                "Core banking's calculator did not answer; nothing was compared. " + (replayed.IsFailure ? replayed.Error : "The CRMS's estimate is never used for a replay."), []));

        var differences = new List<string>();
        var lines = v.Lines.OrderBy(l => l.Period).ToList();
        var again = replayed.Value.Installments.OrderBy(i => i.PeriodNumber).ToList();
        if (lines.Count != again.Count)
            differences.Add($"{lines.Count} instalments recorded, {again.Count} recalculated.");
        foreach (var (l, i) in lines.Zip(again))
        {
            if (l.DueDate != DateOnly.FromDateTime(i.DueDate)) differences.Add($"Line {l.Period}: due {l.DueDate:yyyy-MM-dd}, recalculated {i.DueDate:yyyy-MM-dd}.");
            if (l.PrincipalDue != i.PrincipalDue) differences.Add($"Line {l.Period}: principal {l.PrincipalDue:0.00}, recalculated {i.PrincipalDue:0.00}.");
            if (l.InterestDue != i.InterestDue) differences.Add($"Line {l.Period}: interest {l.InterestDue:0.00}, recalculated {i.InterestDue:0.00}.");
        }
        return ApplicationResult<ScheduleReplayDto>.Success(new ScheduleReplayDto(v.Id, v.VersionNumber, holds, differences.Count == 0,
            differences.Count == 0 ? "Core banking's calculator reproduces the recorded schedule from its recorded terms." : "Recalculation differs.",
            differences));
    }

    /// <summary>The calculator request for the terms a version was recorded with; null when they are incomplete.</summary>
    public static ScheduleCalculationRequest? ReplayRequest(IReadOnlyDictionary<string, string?> t, ScheduleVersion v)
    {
        static int? I(string? s) => int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i) ? i : null;
        static decimal? D(string? s) => decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        var product = I(t.GetValueOrDefault("productId")) ?? v.CbsProductId;
        var rate = D(t.GetValueOrDefault("interestRatePerPeriod")) ?? D(t.GetValueOrDefault("annualInterestRate"));
        if (product is null || rate is null || !DateOnly.TryParse(t.GetValueOrDefault("disbursementDate"), System.Globalization.CultureInfo.InvariantCulture, out var disbursed))
            return null;
        static bool Is(string? s, string word) => s?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
        var frequency = Is(t.GetValueOrDefault("repaymentFrequency"), "week") ? 1 : Is(t.GetValueOrDefault("repaymentFrequency"), "day") ? 0 : 2;
        return new ScheduleCalculationRequest(
            ProductId: product.Value,
            Principal: v.PrincipalBasis,
            NumberOfRepayments: I(t.GetValueOrDefault("numberOfRepayments")) ?? v.InstalmentCount,
            RepaymentEvery: I(t.GetValueOrDefault("repaymentEvery")) ?? 1,
            RepaymentFrequencyType: frequency,
            InterestRatePerPeriod: rate.Value,
            InterestRateFrequencyType: Is(t.GetValueOrDefault("interestRateFrequency"), "month") ? 2 : 3,
            AmortizationType: Is(t.GetValueOrDefault("amortizationType"), "installment") || Is(t.GetValueOrDefault("amortizationType"), "instalment") ? 1 : 0,
            InterestType: Is(t.GetValueOrDefault("interestType"), "flat") ? 1 : 0,
            InterestCalculationPeriodType: Is(t.GetValueOrDefault("interestCalculationPeriod"), "daily") ? 0 : 1,
            ExpectedDisbursementDate: disbursed.ToDateTime(TimeOnly.MinValue),
            GraceOnPrincipalPayment: I(t.GetValueOrDefault("graceOnPrincipal")) is > 0 and var gp ? gp : null,
            GraceOnInterestPayment: I(t.GetValueOrDefault("graceOnInterestPayment")) is > 0 and var gi ? gi : null);
    }
}
