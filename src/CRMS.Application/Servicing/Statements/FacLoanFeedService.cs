using CRMS.Application.Cash;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Statements;

/// <summary>
/// What the FAC loan dashboard reads (CRMS-LR-016 Journeys A to E, MOD-1 to MOD-5, MOD-7): a FAC's portfolio and
/// register, each facility's summary, balance and opening position, its schedule, and its pending and held items. The
/// portal and staff read the same figures; the portal only its own FAC's booked RH-SHF loans (FAC-R003, FAC-020, FAC-021).
/// Read-only: nothing here writes a figure (FAC-R001, FAC-028). Every figure is core banking's, as the CRMS last read it
/// (FAC-R002). Calls are made one after another, never together: one DbContext per scope.
/// </summary>
public class FacLoanFeedService
{
    public const string BalanceUnavailable = "Balance temporarily unavailable — awaiting financial reconciliation.";
    public const string NoBookedLoan = "No booked loan yet. An approved offer appears here only once core banking holds the loan.";
    public const string UnderCertificationMessage = "Opening position under certification.";
    public const int MaxPageSize = 100;

    private readonly PortalFacilityResolver _resolver;
    private readonly IFacStatementRepository _statements;
    private readonly ILoanServicingRepository _repo;
    private readonly IScheduleVersionRepository _versions;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IOpeningBalanceCertifications _certifications;
    private readonly IGrainAllocationRepository _grain;
    private readonly IRepaymentReservationRepository _reservations;
    private readonly ICashRepaymentRepository _cash;
    private readonly IFinancialPostingRepository _postings;
    private readonly TimeProvider _clock;

    public FacLoanFeedService(PortalFacilityResolver resolver, IFacStatementRepository statements, ILoanServicingRepository repo,
        IScheduleVersionRepository versions, IFinancialSwitches switches, IServicingPolicy policy, IOpeningBalanceCertifications certifications,
        IGrainAllocationRepository grain, IRepaymentReservationRepository reservations, ICashRepaymentRepository cash,
        IFinancialPostingRepository postings, TimeProvider? clock = null)
    {
        _resolver = resolver;
        _statements = statements;
        _repo = repo;
        _versions = versions;
        _switches = switches;
        _policy = policy;
        _certifications = certifications;
        _grain = grain;
        _reservations = reservations;
        _cash = cash;
        _postings = postings;
        _clock = clock ?? TimeProvider.System;
    }

    public DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether the dashboard is on for this facility: read-back and the FAC statements switch.</summary>
    public async Task<bool> EnabledForAsync(CreditFacility f, CancellationToken ct) =>
        await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct)
        && await _switches.IsOnAsync(FinancialSwitchNames.FacLoanStatementsEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    /// <summary>The asking FAC's own booked RH-SHF facility, with the dashboard on; the same not-found for anything else.</summary>
    public async Task<(CreditFacility? Facility, PortalServicingRefusal? Refusal, string? Message)> ResolveAsync(PortalServicingRequest request,
        CancellationToken ct)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(request, ct);
        if (f is null) return (null, refusal, message);
        if (!await _resolver.SwitchOnAsync(FinancialSwitchNames.FacLoanStatementsEnabled, f, ct))
            return (null, PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        return (f, null, null);
    }

    // ── Portfolio and register (Journey A, MOD-1, MOD-2) ─────────────────────────────────────────────

    public async Task<PortalServicingResult<FacPortfolioDto>> PortfolioAsync(FacPortfolioQuery q, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q.FacId))
            return PortalServicingResult<FacPortfolioDto>.No(PortalServicingRefusal.NotFound, PortalFacilityResolver.NotFoundMessage);
        var facId = q.FacId.Trim();
        // Booked means core banking holds the loan: an approved offer is never a facility here (FAC-R005, FAC-004).
        var booked = (await _statements.GetFacilitiesOfBorrowerAsync(FacilityTrack.Rhshf, facId, ct))
            .Where(f => f.CbsLoanId is not null && string.Equals(f.BorrowerPartyId?.Trim(), facId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.BookingDate ?? DateOnly.MaxValue).ThenBy(f => f.FacilityReference, StringComparer.Ordinal)
            .ToList();
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, MaxPageSize);
        if (booked.Count == 0)
            return PortalServicingResult<FacPortfolioDto>.Ok(new FacPortfolioDto(facId, false, NoBookedLoan, [], 0, page, size, []));

        var enabled = new List<CreditFacility>();
        foreach (var f in booked)
            if (await EnabledForAsync(f, ct)) enabled.Add(f);
        if (enabled.Count == 0)
            return PortalServicingResult<FacPortfolioDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);

        var rows = new List<(CreditFacility F, FacFacilitySummaryDto S)>();
        foreach (var f in enabled)
            rows.Add((f, await SummaryOfAsync(f, ct)));

        // Each currency on its own: nothing is added across currencies (FAC-025). A facility without a current balance
        // is left out of the money totals and counted, never taken as zero.
        var totals = rows.GroupBy(r => r.F.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var current = g.Where(r => r.S.Balance.Available).Select(r => r.S.Balance).ToList();
            var missing = g.Count() - current.Count;
            return new FacPortfolioCurrencyTotalsDto(g.Key, g.Count(), g.Sum(r => r.F.FacilityLimit),
                current.Sum(b => b.DrawnPrincipal ?? 0m), current.Sum(b => b.OutstandingPrincipal ?? 0m),
                current.Sum(b => b.TotalOutstandingObligation ?? 0m), current.Sum(b => b.ConfirmedRepayments ?? 0m),
                current.Sum(b => b.AmountCurrentlyDue ?? 0m), current.Sum(b => b.AmountOverdue ?? 0m),
                current.Where(b => b.NextDueDate is not null).Select(b => b.NextDueDate).Min(), missing, missing == 0);
        }).ToList();

        static bool Eq(string? a, string? b) => string.IsNullOrWhiteSpace(b) || string.Equals(a?.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        var filtered = rows.Where(r => Eq(r.F.Programme, q.Programme) && Eq(r.F.Season, q.Season) && Eq(r.F.Status.ToString(), q.Status)
                                       && Eq(r.F.Currency, q.Currency) && Eq(r.F.ProductCode, q.Product)
                                       && (string.IsNullOrWhiteSpace(q.Search)
                                           || r.F.FacilityReference.Contains(q.Search.Trim(), StringComparison.OrdinalIgnoreCase)
                                           || r.F.SourceReference.Contains(q.Search.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var register = filtered.Skip((page - 1) * size).Take(size).Select(r => new FacFacilityRegisterRowDto(
            r.F.FacilityReference, r.F.SourceReference, r.F.Cycle, r.F.Programme, r.F.Season, r.F.ProductCode, r.F.Status.ToString(), r.F.Currency,
            r.F.ApprovedAmount, r.F.BookingDate, r.S.Terms?.MaturityDate, r.S.Balance.Available, r.S.Balance.TotalOutstandingObligation,
            r.S.Balance.NextDueDate, r.S.Balance.ReconciliationStatus, r.S.OpeningBalance.Status)).ToList();
        return PortalServicingResult<FacPortfolioDto>.Ok(new FacPortfolioDto(facId, true, null, totals, filtered.Count, page, size, register));
    }

    // ── One facility (Journey B, D) ──────────────────────────────────────────────────────────────────

    public async Task<PortalServicingResult<FacFacilitySummaryDto>> SummaryAsync(PortalServicingRequest request, CancellationToken ct = default)
    {
        var (f, refusal, message) = await ResolveAsync(request, ct);
        return f is null
            ? PortalServicingResult<FacFacilitySummaryDto>.No(refusal!.Value, message!)
            : PortalServicingResult<FacFacilitySummaryDto>.Ok(await SummaryOfAsync(f, ct));
    }

    public async Task<FacFacilitySummaryDto> SummaryOfAsync(CreditFacility f, CancellationToken ct = default)
    {
        var hours = await GetRepaymentsViewHandler.FreshnessHoursAsync(_policy, ct);
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        var lastGood = latest is { IsAvailable: true } ? latest : await _repo.GetLatestAvailableProjectionAsync(f.Id, ct);
        var reconciledAt = await _repo.GetLastReconciledAtAsync(f.Id, ct);
        var balance = Balance(f, latest, lastGood, reconciledAt, hours, UtcNow);
        var opening = Opening(await _certifications.GetAsync(f.Id, ct));
        var terms = Terms(BalanceProjectionBuilder.ReadTerms(lastGood?.ScheduleTermsJson));
        var pending = (await PendingOfAsync(f, ct)).Items.Count;
        var authoritative = balance.Available && balance.ReconciliationStatus == "CLEAN" && opening.Authoritative;
        return new FacFacilitySummaryDto(f.FacilityReference, f.SourceReference, f.Cycle, f.Programme, f.Season, f.ProductCode, f.ProductVersionNumber,
            f.Currency, f.Status.ToString(), f.ApprovedAmount, f.FacilityLimit, f.DrawnPrincipal, CreditFacility.Mask(f.CbsLoanAccountNumber),
            f.RepaymentAccountNumberMasked, f.BookingDate, f.DisbursementDate, terms, balance, opening, authoritative, pending);
    }

    /// <summary>
    /// The balance under its own labels (§6), or none: a read older than the freshness limit, or one core banking could not
    /// give, is "not available" with no figures, never zero (FAC-006, FAC-007, DISP). A mismatch keeps core banking's figures
    /// and says MISMATCH (FAC-027).
    /// </summary>
    public static FacBalanceDto Balance(CreditFacility f, LoanBalanceProjection? latest, LoanBalanceProjection? lastGood, DateTime? reconciledAt,
        int hours, DateTime now)
    {
        FacBalanceDto None(string status, bool stale, string message) => new(false, message, status, stale, hours, latest?.AsOf, lastGood?.AsOf,
            reconciledAt, latest?.ProjectionVersion, f.FacilityLimit, null, null, null, null, null, null, null, null, null, null, null, null, null);

        if (latest is null || !latest.IsAvailable)
            return None(ServicingPortalVocabulary.Status(ServicingReconciliationStatus.Unavailable), true, BalanceUnavailable);
        if (GetRepaymentsViewHandler.IsStale(latest.AsOf, hours, now))
            return None(ServicingPortalVocabulary.Status(ServicingReconciliationStatus.Stale), true,
                $"{BalanceUnavailable} The last figures from core banking are more than {hours} hours old.");
        var p = latest;
        decimal? charges = p.OutstandingFees is null && p.OutstandingPenalties is null ? null : (p.OutstandingFees ?? 0m) + (p.OutstandingPenalties ?? 0m);
        return new FacBalanceDto(true, null, ServicingPortalVocabulary.Status(p.ReconciliationStatus), false, hours, p.AsOf, p.AsOf, reconciledAt,
            p.ProjectionVersion, f.FacilityLimit, p.DrawnPrincipal, p.OutstandingPrincipal, p.PostedUnpaidInterest, p.AccruedUnpostedInterest, charges,
            p.TotalOutstanding, p.DueNow, p.Overdue, p.DaysInArrears, p.OverpaidCredit, p.ConfirmedRepaymentsTotal, p.NextDueDate, p.NextDueAmount);
    }

    public static FacOpeningBalanceDto Opening(OpeningBalanceCertificationView? c) => c switch
    {
        null => new("NOT_HISTORICAL", true, null, null, null, null, null, null, null, null),
        { State: OpeningBalanceCertificationState.Certified } => new("CERTIFIED", true, null, c.OpeningDate, c.Principal, c.Interest, c.Fees,
            c.Penalties, c.CertifiedAt, c.Reference),
        _ => new("UNDER_CERTIFICATION", false, UnderCertificationMessage, c.OpeningDate == DateOnly.MinValue ? null : c.OpeningDate, null, null, null, null, null, c.Reference),
    };

    public static FacFacilityTermsDto? Terms(ServicingScheduleTerms? t) => t is null ? null : new FacFacilityTermsDto(t.AnnualInterestRate,
        t.InterestMethod, t.AmortizationMethod, t.Instalments, t.RepaymentFrequency, t.RepaymentEvery, t.GraceOnPrincipalPeriods,
        t.GraceOnInterestPeriods, t.FirstDueDate, t.MaturityDate);

    // ── Pending and held (FAC-013, MOD-7) ────────────────────────────────────────────────────────────

    public async Task<PortalServicingResult<FacPendingItemsDto>> PendingAsync(PortalServicingRequest request, CancellationToken ct = default)
    {
        var (f, refusal, message) = await ResolveAsync(request, ct);
        return f is null
            ? PortalServicingResult<FacPendingItemsDto>.No(refusal!.Value, message!)
            : PortalServicingResult<FacPendingItemsDto>.Ok(await PendingOfAsync(f, ct));
    }

    /// <summary>
    /// Everything on the facility that is not a confirmed repayment and so is in no balance: grain not yet posted, cash not
    /// yet applied or in suspense, money reserved, payment notices, failed nightly debits and differences BOA is reviewing.
    /// Borrower-facing only: no staff notes, names or internal investigation detail (MOD-7, SEC16).
    /// </summary>
    public async Task<FacPendingItemsDto> PendingOfAsync(CreditFacility f, CancellationToken ct = default)
    {
        var items = new List<FacPendingItemDto>();
        var mirrored = (await _repo.GetEventsAsync(f.Id, ct)).Select(e => e.CbsTransactionId.ToString()).ToHashSet();

        foreach (var a in (await _grain.GetForFacilityAsync(f.Id, ct)).OrderBy(a => a.ReceivedAt))
        {
            // Posted and already in the mirror is a confirmed repayment, on the statement, not pending.
            if (a.CbsTransactionReference is { } cbs && mirrored.Contains(cbs)) continue;
            var status = a.Status switch
            {
                GrainAllocationStatus.Held => "HELD",
                GrainAllocationStatus.Reserved or GrainAllocationStatus.AwaitingApproval or GrainAllocationStatus.Approved => "AWAITING_APPROVAL",
                GrainAllocationStatus.Posting or GrainAllocationStatus.Posted => "AWAITING_CONFIRMATION",
                GrainAllocationStatus.PostingUnknown => "UNDER_REVIEW",
                GrainAllocationStatus.ReversalRequested => "REVERSAL_REQUESTED",
                _ => null,
            };
            if (status is null) continue;
            items.Add(new FacPendingItemDto("GRAIN", status, a.Reference, DateOnly.FromDateTime(a.ReceivedAt),
                a.AppliedAmount > 0 ? a.AppliedAmount : a.NetValue, a.Currency,
                $"Grain offset, GMP batch {a.BatchReference}, {a.Commodity ?? "commodity"} {(a.AppliedQuantityMt > 0 ? a.AppliedQuantityMt : a.RequestedQuantityMt):0.###} MT: not yet a repayment."));
        }

        var cashLines = (await _cash.GetLinesOfFacilityAsync(f.Id, ct)).Where(l => l.IsCredit).ToList();
        var listedLines = new HashSet<Guid>();
        foreach (var l in cashLines.OrderBy(l => l.ValueDate))
        {
            var posting = l.PostingInstructionId is { } pid ? (await _postings.GetAsync(pid, ct))?.Status : null;
            var status = CashPortalService.PortalStatus(CashPaymentStages.Of(l, posting));
            if (status is "CONFIRMED" or "REVERSED") continue;
            listedLines.Add(l.Id);
            items.Add(new FacPendingItemDto("CASH", status, l.LineReference, l.ValueDate, l.Amount, l.Currency,
                status == "IN_SUSPENSE" ? "Money received into a BOA collection account, held while BOA identifies it: not yet a repayment."
                                        : "Money received into a BOA collection account, not yet applied to the loan."));
        }

        foreach (var r in (await _reservations.GetReservationsAsync(f.Id, ct)).Where(r => r.IsActive).OrderBy(r => r.ReservedAt))
        {
            // Grain reservations are listed with their allocation; a cash one with its bank line.
            if (r.Channel == ReservationChannel.Grain) continue;
            if (r.StatementLineId is { } line && listedLines.Contains(line)) continue;
            items.Add(new FacPendingItemDto("RESERVED", "RESERVED", r.SourceReference ?? r.SourceKey, DateOnly.FromDateTime(r.ReservedAt), r.Amount, r.Currency,
                "Amount set aside against the loan for a repayment being processed: not yet a repayment."));
        }

        foreach (var n in (await _cash.GetNoticesOfFacilityAsync(f.Id, ct)).Where(n => n.Status != CashPaymentNoticeStatus.LinedUp).OrderBy(n => n.ReceivedAt))
            items.Add(new FacPendingItemDto("PAYMENT_NOTICE", "NOT_A_REPAYMENT", n.PortalNoticeId, n.PaidOn, n.Amount, n.Currency,
                CashPortalService.NoticeNotARepayment));

        foreach (var d in (await _repo.GetDebitFailuresAsync(f.Id, ct)).OrderByDescending(d => d.ExecutionDate).Take(12))
            items.Add(new FacPendingItemDto("DEBIT_FAILED", "NOT_COLLECTED", $"SI-{d.ExecutionDate:yyyyMMdd}", d.ExecutionDate, d.AmountDue, f.Currency,
                "The nightly debit could not collect this instalment from your BOA account; nothing was taken."));

        foreach (var x in (await _repo.GetExceptionsAsync(f.Id, ct)).Where(x => x.Status == ServicingExceptionStatus.Open).OrderBy(x => x.FirstSeenAt))
            items.Add(new FacPendingItemDto("RECONCILIATION", "UNDER_REVIEW", GetPortalReconciliationHandler.Code(x.ExceptionType.ToString()),
                DateOnly.FromDateTime(x.FirstSeenAt), null, f.Currency, "BOA is reviewing a difference between its records for this loan."));

        return new FacPendingItemsDto(f.FacilityReference, f.Currency, items);
    }

    // ── Schedule document (Journey C, §7) ───────────────────────────────────────────────────────────

    /// <summary>
    /// The loan's schedule as a document: the active recorded version where schedule versions are on, otherwise core
    /// banking's schedule from the last read. A held version is served only to staff, marked Indicative / Not booked.
    /// No schedule is ever worked out by the CRMS: without one from core banking, there is none (FAC-R005).
    /// </summary>
    public async Task<FacScheduleDocumentDto> ScheduleOfAsync(CreditFacility f, bool staff, FacDocumentBranding branding, DateTime generatedAt,
        int? pinnedScheduleVersion = null, int? pinnedProjectionVersion = null, CancellationToken ct = default)
    {
        var header = FacStatementBuilder.Header(f, branding, null, null);
        var projections = await _repo.GetProjectionsAsync(f.Id, ct);
        var lastGood = pinnedProjectionVersion is { } pv
            ? projections.FirstOrDefault(p => p.ProjectionVersion == pv)
            : projections.Where(p => p.IsAvailable).OrderBy(p => p.ProjectionVersion).LastOrDefault();
        var latest = projections.OrderBy(p => p.ProjectionVersion).LastOrDefault();
        var status = ServicingPortalVocabulary.Status(latest is { IsAvailable: true } ? latest.ReconciliationStatus : ServicingReconciliationStatus.Unavailable);
        var terms = Terms(BalanceProjectionBuilder.ReadTerms(lastGood?.ScheduleTermsJson));
        var asOfDay = lastGood is null ? CreditFacility.BankDate(generatedAt) : CreditFacility.BankDate(lastGood.AsOf);
        var paid = BalanceProjectionBuilder.ReadSchedule(lastGood?.ScheduleJson).GroupBy(r => (r.Period, r.DueDate)).ToDictionary(g => g.Key, g => g.First());

        FacScheduleDocumentDto Doc(string basis, string label, Guid? id, int? version, DateOnly? effective, string? fingerprint,
            IReadOnlyList<FacScheduleLineDto> lines) => new(null, true, null, header, basis, label, id, version, effective, fingerprint, terms, lines,
            lines.Sum(l => l.PrincipalDue), lines.Sum(l => l.InterestDue), lines.Sum(l => l.ChargesDue), lines.Sum(l => l.TotalDue), status, generatedAt,
            lastGood?.AsOf, branding.Footer);

        FacScheduleLineDto Line(int period, DateOnly due, decimal? opening, decimal principal, decimal interest, decimal charges, decimal total, decimal? closing)
        {
            var p = paid.GetValueOrDefault((period, due));
            var paidAmount = p?.TotalPaid ?? 0m;
            var outstanding = p?.TotalOutstanding ?? total;
            var lineStatus = p?.Complete == true ? "PAID"
                : due < asOfDay && outstanding > 0 ? "OVERDUE"
                : paidAmount > 0 ? "PART_PAID"
                : due == asOfDay ? "DUE" : "NOT_DUE";
            return new FacScheduleLineDto(period, due, opening, principal, interest, charges, total, paidAmount, outstanding, lineStatus, closing);
        }

        var versionsOn = await PortalScheduleVersions.ServedFromVersionsAsync(_switches, f, ct);
        if (versionsOn)
        {
            var all = await _versions.GetAllAsync(f.Id, ct);
            var chosen = pinnedScheduleVersion is { } sv
                ? all.FirstOrDefault(v => v.VersionNumber == sv)
                : all.FirstOrDefault(v => v.Status == ScheduleVersionStatus.Active);
            var indicative = false;
            if (chosen is null && pinnedScheduleVersion is null && staff)
            {
                chosen = all.Where(v => v.Status == ScheduleVersionStatus.Held).OrderBy(v => v.VersionNumber).LastOrDefault();
                indicative = chosen is not null;
            }
            if (chosen is not null && (staff || chosen.Status != ScheduleVersionStatus.Held))
            {
                indicative |= chosen.Status == ScheduleVersionStatus.Held;
                var lines = chosen.Lines.OrderBy(l => l.Period).Select(l => Line(l.Period, l.DueDate, l.OpeningPrincipal, l.PrincipalDue, l.InterestDue,
                    l.FeesDue + l.PenaltiesDue, l.TotalDue, l.ClosingPrincipal)).ToList();
                return Doc(indicative ? "INDICATIVE" : "BOOKED",
                    indicative ? "Indicative / Not booked: core banking's schedule held back by the CRMS, not in force" : "Booked schedule (core banking)",
                    chosen.Id, chosen.VersionNumber, DateOnly.FromDateTime(chosen.ActivatedAt ?? chosen.CreatedAt), chosen.Fingerprint, lines);
            }
        }

        if (lastGood?.ScheduleJson is not null)
        {
            var rows = BalanceProjectionBuilder.ReadSchedule(lastGood.ScheduleJson);
            var closingOf = PortalScheduleContract.Instalments(rows).ToDictionary(i => i.Number, i => i.OutstandingScheduledPrincipal);
            var lines = rows.OrderBy(r => r.Period).Select(r =>
            {
                var closing = closingOf.GetValueOrDefault(r.Period);
                return Line(r.Period, r.DueDate, closing + r.PrincipalDue, r.PrincipalDue, r.InterestDue, r.FeesDue + r.PenaltiesDue, r.TotalDue, closing);
            }).ToList();
            var built = PortalScheduleVersions.Build(projections.Where(p => p.ProjectionVersion <= lastGood.ProjectionVersion).ToList());
            var version = built.Count == 0 ? (int?)null : built[^1].ScheduleVersion;
            return Doc("BOOKED", "Booked schedule (core banking)", null, version,
                built.Count == 0 ? null : DateOnly.FromDateTime(built[^1].FirstSeenAt), lastGood.ScheduleHash, lines);
        }

        return new FacScheduleDocumentDto(null, false, "The schedule has not been read from core banking yet.", header, "BOOKED",
            "Booked schedule (core banking)", null, null, null, null, terms, [], 0, 0, 0, 0, status, generatedAt, lastGood?.AsOf, branding.Footer);
    }

    public async Task<FacDocumentBranding> BrandingAsync(CancellationToken ct)
    {
        string header, footer;
        try { header = await _policy.GetAsync<string>(ServicingPolicyKeys.StatementHeaderText, ct); }
        catch { header = "Loan Statement"; }
        try { footer = await _policy.GetAsync<string>(ServicingPolicyKeys.StatementFooterText, ct); }
        catch { footer = ""; }
        return new FacDocumentBranding(string.IsNullOrWhiteSpace(header) ? "Loan Statement" : header, footer ?? "");
    }

    public async Task<int> MaxLinesAsync(CancellationToken ct)
    {
        try
        {
            var n = await _policy.GetAsync<int>(ServicingPolicyKeys.StatementMaxLines, ct);
            return n > 0 ? n : 2000;
        }
        catch { return 2000; }
    }

    /// <summary>Grain facts per core banking transaction, for statement lines (OB-5).</summary>
    public async Task<IReadOnlyDictionary<long, FacGrainDetailDto>> GrainByTransactionAsync(Guid facilityId, CancellationToken ct)
    {
        var map = new Dictionary<long, FacGrainDetailDto>();
        foreach (var a in await _grain.GetForFacilityAsync(facilityId, ct))
            if (a.CbsTransactionReference is { } r && long.TryParse(r, out var tx))
                map[tx] = new FacGrainDetailDto(a.Reference, a.BatchReference, a.Commodity, a.AppliedQuantityMt > 0 ? a.AppliedQuantityMt : a.RequestedQuantityMt,
                    a.ValuationVersion ?? a.PriceReference ?? a.CommodityValuationFingerprint, a.ConfirmedAmount);
        return map;
    }

    /// <summary>The mixed-repayment group each core banking transaction belongs to, from the per-loan reservations.</summary>
    public async Task<IReadOnlyDictionary<long, string>> MixedGroupsAsync(Guid facilityId, CancellationToken ct)
    {
        var map = new Dictionary<long, string>();
        foreach (var r in await _reservations.GetReservationsAsync(facilityId, ct))
            if (r.GroupReference is { } g && r.CbsTransactionReference is { } c && long.TryParse(c, out var tx))
                map[tx] = g;
        return map;
    }
}
