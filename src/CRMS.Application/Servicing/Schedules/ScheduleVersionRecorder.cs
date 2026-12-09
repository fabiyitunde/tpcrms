using System.Globalization;
using System.Text.Json;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>Why and how a schedule is being recorded.</summary>
/// <param name="RaiseExceptions">Open a reconciliation exception for a held version straight away. The
/// read-back passes false and takes the finding into its own comparison instead, so one place decides
/// what is open.</param>
public sealed record ScheduleCaptureRequest(
    ScheduleVersionSource Source,
    string Reason,
    string? CorrelationId,
    bool RaiseExceptions);

public enum ScheduleCaptureOutcome
{
    /// <summary>Core banking holds no schedule for the loan yet.</summary>
    NoSchedule,
    /// <summary>A version with exactly these lines is already recorded: nothing new.</summary>
    Unchanged,
    Activated,
    Held,
}

public sealed record ScheduleCaptureResult(ScheduleCaptureOutcome Outcome, ScheduleVersion? Version, ServicingFinding? Finding = null,
    string? Error = null);

/// <summary>
/// Records a booked loan's schedule from core banking as a <see cref="ScheduleVersion"/> (CRMS-LR-004): at
/// booking, on every read-back, and after an approved amendment. Core banking computes the schedule; the
/// CRMS only copies it, checks it and decides whether to trust it. A schedule is made active only when the
/// facility is a confirmed booking, the schedule names the facility's core banking product (its approved
/// calculation policy), the invariants hold, and the change has authority: the booking itself, or an
/// amendment two people approved. Otherwise it is recorded as held and a person is told; the active
/// schedule does not move. Saving is the caller's.
/// </summary>
public interface IScheduleVersionRecorder
{
    Task<ScheduleCaptureResult> CaptureAsync(CreditFacility facility, FineractLoanWithTransactions read, ScheduleCaptureRequest request,
        CancellationToken ct = default);
}

public class ScheduleVersionRecorder : IScheduleVersionRecorder
{
    private readonly IScheduleVersionRepository _versions;
    private readonly ILoanServicingRepository _servicing;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;
    private readonly ILogger<ScheduleVersionRecorder> _logger;
    private readonly Func<DateTime> _clock;

    public ScheduleVersionRecorder(IScheduleVersionRepository versions, ILoanServicingRepository servicing, ServicingPortalEventWriter portal,
        IFinancialSwitches switches, ILogger<ScheduleVersionRecorder> logger, Func<DateTime>? clock = null)
    {
        _versions = versions;
        _servicing = servicing;
        _portal = portal;
        _switches = switches;
        _logger = logger;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<ScheduleCaptureResult> CaptureAsync(CreditFacility facility, FineractLoanWithTransactions read, ScheduleCaptureRequest request,
        CancellationToken ct = default)
    {
        if (read.Loan.RepaymentSchedule.Count == 0 || facility.CbsLoanId is null)
            return new ScheduleCaptureResult(ScheduleCaptureOutcome.NoSchedule, null);

        var now = _clock();
        var capture = ScheduleCaptureBuilder.Build(facility, read, request);
        var linesFingerprint = ScheduleFingerprint.OfLines(capture.Lines);

        // The same lines are the same schedule, however many reads find them (AM-022).
        var known = await _versions.FindByLinesFingerprintAsync(facility.Id, linesFingerprint, ct);
        if (known is not null)
            return new ScheduleCaptureResult(ScheduleCaptureOutcome.Unchanged, known,
                known.Status == ScheduleVersionStatus.Held ? HeldFinding(known, null, linesFingerprint) : null);

        var active = await _versions.GetActiveAsync(facility.Id, ct);
        var awaiting = (await _versions.GetAmendmentsAwaitingReadBackAsync(facility.Id, ct))
            .Where(a => a.Kind != ScheduleAmendmentKind.AdoptCoreBankingSchedule)
            .OrderByDescending(a => a.DecidedAt).FirstOrDefault();
        if (awaiting is not null)
            capture = capture with
            {
                Source = ScheduleVersionSource.Reschedule,
                Reason = $"{awaiting.Kind} {awaiting.Reference} approved by {awaiting.DecidedByName}: {awaiting.Reason}",
                AmendmentRequestId = awaiting.Id,
                CbsRescheduleRequestId = awaiting.CbsRescheduleRequestId,
            };

        var (holdReason, holdType) = HoldReason(facility, capture, active, awaiting);
        var number = await _versions.GetMaxVersionNumberAsync(facility.Id, ct) + 1;
        var recorded = ScheduleVersion.Record(capture, number, active?.Id, holdReason, now);
        if (recorded.IsFailure)
            return new ScheduleCaptureResult(ScheduleCaptureOutcome.NoSchedule, null, Error: recorded.Error);
        var version = recorded.Value;

        if (version.Status == ScheduleVersionStatus.Active)
        {
            active?.Supersede(version.Id, now);
            awaiting?.RecordApplied(version.Id, now);
        }
        await _versions.AddAsync(version, ct);

        ServicingFinding? finding = null;
        if (version.Status == ScheduleVersionStatus.Held)
        {
            finding = HeldFinding(version, holdType, linesFingerprint);
            if (request.RaiseExceptions)
                await OpenExceptionAsync(facility, finding, now, ct);
            _logger.LogWarning("Schedule version {Number} of {Facility} held: {Reason}", version.VersionNumber, facility.FacilityReference, version.HeldReason);
        }
        else
        {
            await RaisePortalEventsAsync(facility, version, active, now, request.CorrelationId, ct);
        }

        return new ScheduleCaptureResult(
            version.Status == ScheduleVersionStatus.Active ? ScheduleCaptureOutcome.Activated : ScheduleCaptureOutcome.Held, version, finding);
    }

    /// <summary>The difference a held version is: kept open until two people adopt the version or resolve it.</summary>
    public static ServicingFinding HeldFinding(ScheduleVersion held, ServicingExceptionType? holdType, string linesFingerprint)
    {
        var type = !held.InvariantsPassed ? ServicingExceptionType.ScheduleInvariantFailed
            : holdType ?? (held.HeldReason?.Contains("product", StringComparison.OrdinalIgnoreCase) == true
                ? ServicingExceptionType.ScheduleProductMismatch
                : held.HeldReason?.Contains("confirmed booking", StringComparison.OrdinalIgnoreCase) == true
                    ? ServicingExceptionType.FacilityStatusMismatch
                    : ServicingExceptionType.ScheduleChangedOutsideCrms);
        return new ServicingFinding(type, ServicingExceptionSeverity.High, "a schedule the CRMS can make active",
            $"schedule version {held.VersionNumber}, held", held.HeldReason ?? "Held.", SubjectKey: HeldSubjectKey(linesFingerprint));
    }

    public static string HeldSubjectKey(string linesFingerprint) => $"SCH:{linesFingerprint[..16]}";

    /// <summary>Why the schedule cannot be made active (LIFE activation rules), or null when it can.</summary>
    private static (string? Reason, ServicingExceptionType? Type) HoldReason(CreditFacility facility, ScheduleCapture capture,
        ScheduleVersion? active, ScheduleAmendmentRequest? awaiting)
    {
        if (facility.Status is not (CreditFacilityStatus.Booked or CreditFacilityStatus.Active or CreditFacilityStatus.Settled
            or CreditFacilityStatus.Overpaid))
            return ("The facility is not a confirmed booking yet, so its schedule cannot be the final one (BR-001).", ServicingExceptionType.FacilityStatusMismatch);
        if (capture.TermsProductId is null && capture.FacilityCbsProductId is null)
            return ("Core banking named no product for the schedule and the facility records none: there is no approved calculation policy to hold it to (AM-018).",
                ServicingExceptionType.ScheduleProductMismatch);
        if (capture.TermsProductId is { } built && capture.FacilityCbsProductId is { } approved && built != approved)
            return ($"The schedule was calculated under core banking product {built}, but the facility was approved under product {approved}.",
                ServicingExceptionType.ScheduleProductMismatch);
        if (active is not null && awaiting is null)
            return ($"Core banking's schedule changed from version {active.VersionNumber} with no amendment approved in the CRMS. " +
                    "It is recorded but not made active until two people adopt it.", ServicingExceptionType.ScheduleChangedOutsideCrms);
        return (null, null);
    }

    private async Task OpenExceptionAsync(CreditFacility facility, ServicingFinding f, DateTime now, CancellationToken ct)
    {
        var existing = await _servicing.GetExceptionsAsync(facility.Id, ct);
        if (existing.Any(x => x.SubjectKey == f.SubjectKey && x.Status == ServicingExceptionStatus.Open))
            return;
        await _servicing.AddExceptionAsync(ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, f.Type, f.Severity,
            f.Expected, f.Actual, f.Detail, null, now, subjectKey: f.SubjectKey), ct);
    }

    /// <summary>SCHEDULE_ACTIVATED, and SCHEDULE_SUPERSEDED for the version it replaced (EVT-SCH), RH-SHF only,
    /// while both switches are on. In the same unit of work as the version.</summary>
    private async Task RaisePortalEventsAsync(CreditFacility facility, ScheduleVersion version, ScheduleVersion? superseded, DateTime now,
        string? correlationId, CancellationToken ct)
    {
        if (!Programmes.ServicingPortalTracks.Sends(facility.Track)
            || !await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return;
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (superseded is not null)
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.ScheduleSuperseded,
                ScheduleActivationKeys.Superseded(facility.Id, superseded.VersionNumber), now, correlationId, known,
                env => env with { ScheduleSuperseded = new PortalScheduleSupersededPayload(superseded.VersionNumber, superseded.Fingerprint, version.VersionNumber, now) },
                ct);
        await _portal.RaiseAsync(facility, RhshfCallbackEventType.ScheduleActivated,
            ScheduleActivationKeys.Activated(facility.Id, version.VersionNumber), now, correlationId, known,
            env => env with { ActiveSchedule = PortalScheduleVersionPayload.From(version, superseded?.VersionNumber) }, ct);
    }
}

public static class ScheduleActivationKeys
{
    public static string Activated(Guid facilityId, int version) => $"SA:{facilityId:N}:{version}";
    public static string Superseded(Guid facilityId, int version) => $"SS:{facilityId:N}:{version}";
}

/// <summary>Turns core banking's answer into what a schedule version records: lines with opening and closing
/// principal, and the terms in a canonical, culture-free form.</summary>
public static class ScheduleCaptureBuilder
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static ScheduleCapture Build(CreditFacility facility, FineractLoanWithTransactions read, ScheduleCaptureRequest request)
    {
        var loan = read.Loan;
        var basis = loan.Principal > 0 ? loan.Principal : loan.ApprovedPrincipal;
        var lines = Lines(loan.RepaymentSchedule, basis);
        var terms = Terms(read, basis);
        return new ScheduleCapture(
            FacilityId: facility.Id,
            FacilityReference: facility.FacilityReference,
            Track: facility.Track,
            Programme: facility.Programme,
            ProductCode: facility.ProductCode,
            ProductId: facility.ProductId,
            FacilityCbsProductId: facility.CbsProductId,
            CbsLoanId: facility.CbsLoanId!.Value,
            BorrowerPartyName: facility.BorrowerPartyName,
            BorrowerPartyId: facility.BorrowerPartyId,
            Currency: read.CurrencyCode ?? facility.Currency,
            PrincipalBasis: basis,
            TermsProductId: read.Terms?.ProductId,
            TermsCanonical: string.Join("\n", terms.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}")),
            TermsJson: JsonSerializer.Serialize(new SortedDictionary<string, string?>(terms, StringComparer.Ordinal), Json),
            Lines: lines,
            AsOf: read.ReadAtUtc,
            Source: request.Source,
            Reason: request.Reason,
            CorrelationId: request.CorrelationId);
    }

    /// <summary>Opening is the closing of the line before (the scheduled principal for the first); closing is core
    /// banking's principalLoanBalanceOutstanding. Amounts as core banking gave them: no rounding here.</summary>
    public static List<ScheduleLineValues> Lines(IReadOnlyList<FineractSchedulePeriod> periods, decimal basis)
    {
        var lines = new List<ScheduleLineValues>();
        var opening = basis;
        foreach (var p in periods.OrderBy(p => p.Period))
        {
            lines.Add(new ScheduleLineValues(p.Period, DateOnly.FromDateTime(p.FromDate), DateOnly.FromDateTime(p.DueDate), opening,
                p.PrincipalDue, p.InterestDue, p.FeeChargesDue, p.PenaltyChargesDue, p.TotalDue, p.PrincipalOutstanding));
            opening = p.PrincipalOutstanding;
        }
        return lines;
    }

    public static Dictionary<string, string?> Terms(FineractLoanWithTransactions read, decimal basis)
    {
        var t = read.Terms;
        var loan = read.Loan;
        static string? N(decimal? v) => v?.ToString("0.########", CultureInfo.InvariantCulture);
        static string? I(int? v) => v?.ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["productId"] = I(t?.ProductId),
            ["currency"] = read.CurrencyCode,
            ["principal"] = N(basis),
            ["annualInterestRate"] = N(loan.InterestRate),
            ["interestRatePerPeriod"] = N(t?.InterestRatePerPeriod),
            ["interestRateFrequency"] = t?.InterestRateFrequency,
            ["numberOfRepayments"] = I(loan.NumberOfRepayments),
            ["repaymentEvery"] = I(t?.RepaymentEvery),
            ["repaymentFrequency"] = t?.RepaymentFrequency,
            ["termFrequency"] = I(t?.TermFrequency),
            ["interestType"] = t?.InterestType,
            ["amortizationType"] = t?.AmortizationType,
            ["interestCalculationPeriod"] = t?.InterestCalculationPeriod,
            ["daysInYear"] = t?.DaysInYear,
            ["daysInMonth"] = t?.DaysInMonth,
            ["graceOnPrincipal"] = I(t?.GraceOnPrincipal),
            ["graceOnInterestPayment"] = I(t?.GraceOnInterestPayment),
            ["graceOnInterestCharged"] = I(t?.GraceOnInterestCharged),
            ["fixedPrincipalPercentagePerInstallment"] = N(t?.FixedPrincipalPercentagePerInstallment),
            ["installmentAmountInMultiplesOf"] = I(t?.InstallmentAmountInMultiplesOf),
            ["disbursementDate"] = loan.DisbursementDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

    public static IReadOnlyDictionary<string, string?> ReadTerms(string termsJson) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(termsJson, Json) ?? [];

    public static string Canonical(IReadOnlyDictionary<string, string?> terms) =>
        string.Join("\n", terms.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));
}
