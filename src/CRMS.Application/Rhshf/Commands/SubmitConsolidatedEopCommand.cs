using CRMS.Application.Common;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using static CRMS.Application.Rhshf.RhshfStatusMapper;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// §4.1 of the integration brief. Idempotent on SubmissionId: re-submitting the same id returns
/// the same case with a freshly-issued token, never a duplicate case. (The brief's "same
/// case/token" wording is read as "never a duplicate case" being the hard requirement; the token
/// itself is safe to reissue since tokens are short-lived by design — see design doc §6 #5/#7.)
/// </summary>
public record SubmitConsolidatedEopCommand(SubmitConsolidatedEopRequest Request, string RawPayload)
    : IRequest<ApplicationResult<SubmitConsolidatedEopResultDto>>;

public class SubmitConsolidatedEopHandler
    : IRequestHandler<SubmitConsolidatedEopCommand, ApplicationResult<SubmitConsolidatedEopResultDto>>
{
    /// <summary>How a refused amendment's error begins; the API answers it with 409
    /// <c>eop_changed</c>, listing the changed EOPs from the rest of the error list.</summary>
    public const string EopChangedError = "The EOP has changed since the CRMS received this case:";

    /// <summary>How the refusal of an EOP already on another live case begins; the API answers it
    /// with 409 <c>eop_on_another_case</c>, the holders following as <see cref="FormatHolder"/> lines.</summary>
    public const string EopOnAnotherCaseError = "An EOP in this submission is already on another CRMS case:";

    /// <summary>How the refusal of an amendment begins; the API answers it with 409 <c>amendment_refused</c>.</summary>
    public const string AmendmentRefusedError = "The CRMS did not take this amendment:";

    /// <summary>How an amendment naming an unknown case begins; the API answers it with 404 <c>case_not_found</c>.</summary>
    public const string AmendedCaseNotFoundError = "No CRMS case has the reference in amendsReference:";

    public static string FormatHolder(RhshfEopHolder h) => $"{h.EopId}|{h.EopReference}|{h.CaseReference}";

    public static RhshfEopHolder ParseHolder(string line)
    {
        var parts = line.Split('|');
        return new RhshfEopHolder(Guid.Parse(parts[0]), string.IsNullOrEmpty(parts[1]) ? null : parts[1], parts[2]);
    }

    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfTokenService _tokenService;
    private readonly IFineractDirectService _fineract;
    private readonly ILocationRepository _locationRepo;
    private readonly IUnitOfWork _uow;
    private readonly IRhshfScheduleFarmerRepository _schedule;
    private readonly IRhshfEopHolderLookup? _eopHolders;
    private readonly IRhshfOfferRepository? _offers;
    private readonly IRhshfCollateralRepository? _collateral;
    private readonly ILoanProductRepository? _products;

    public SubmitConsolidatedEopHandler(
        IRhshfCreditProfileRepository repo,
        IRhshfTokenService tokenService,
        IFineractDirectService fineract,
        ILocationRepository locationRepo,
        IUnitOfWork uow,
        IRhshfScheduleFarmerRepository schedule,
        IRhshfEopHolderLookup? eopHolders = null,
        IRhshfOfferRepository? offers = null,
        IRhshfCollateralRepository? collateral = null,
        ILoanProductRepository? products = null)
    {
        _repo = repo;
        _tokenService = tokenService;
        _fineract = fineract;
        _locationRepo = locationRepo;
        _uow = uow;
        _schedule = schedule;
        _eopHolders = eopHolders;
        _offers = offers;
        _collateral = collateral;
        _products = products;
    }

    public async Task<ApplicationResult<SubmitConsolidatedEopResultDto>> Handle(
        SubmitConsolidatedEopCommand request, CancellationToken ct = default)
    {
        var req = request.Request;

        if (!string.IsNullOrWhiteSpace(req.AmendsReference))
            return await AmendAsync(request, ct);

        var existing = await _repo.GetBySubmissionIdAsync(req.SubmissionId, ct);
        if (existing is not null)
        {
            // An amended EOP is refused, not ignored: the case keeps the breakdown it was decided
            // on, and the portal must not read this answer as the decision covering the amendment
            // (CRMSQA#3 contract point 4). A plain retry carries the same hashes and passes.
            if (req.Financing?.Eops is { Count: > 0 } incomingEops)
            {
                var changed = existing.ChangedEops(MapEops(incomingEops, req.Financing)!);
                if (changed.Count > 0)
                {
                    var decided = existing.Status is RhshfCaseStatus.Approved or RhshfCaseStatus.Declined
                                  || existing.OfferVersion > 0;
                    return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(
                    [
                        $"{EopChangedError} {existing.Reference} holds a different version of {string.Join(", ", changed)}. "
                        + (decided
                            ? "The CRMS decision on this case was made on the version it holds and does not cover the amended EOP."
                            : "The CRMS keeps the version it received and reviews that one, not the amendment."),
                        .. changed,
                    ]);
                }
            }

            // A repeat is otherwise answered with the case as it stands, but a breakdown the case
            // never received is taken now: ratification is refused without one, and this is the
            // only way the portal can supply it after the fact. One already held is never replaced,
            // and past offer acceptance the repeat stays the plain idempotent answer it always was —
            // a retry must not start failing. A breakdown that does not reconcile is refused, as it
            // would be on a first submission.
            if (req.Financing is not null && existing.CanTakeLateFinancing)
            {
                var attached = existing.AttachLateFinancing(MapFinancing(req.Financing, req.FarmerCounts)!);
                if (attached.IsFailure)
                    return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(attached.Error);
            }

            // The farmer list is taken at any stage, even after acceptance: it changes no amount and
            // no decision, and it is the only way cases submitted before the portal sent it (Grandbai
            // among them) can be found by the party-exposure lookup. Taken once, never replaced.
            if (req.FarmerSchedule is { Count: > 0 }
                && await _schedule.CountForProfileAsync(existing.Id, ct) == 0)
            {
                var scheduled = await AddScheduleAsync(existing, req.FarmerSchedule, ct);
                if (scheduled.IsFailure)
                    return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(scheduled.Error);
            }

            var existingResponse = IssueTokenAndBuildResponse(existing);
            await _uow.SaveChangesAsync(ct);
            return ApplicationResult<SubmitConsolidatedEopResultDto>.Success(existingResponse);
        }

        // A new case for an EOP another live case already holds would finance the same farmers twice.
        // An amendment to a case comes with amendsReference instead.
        var heldElsewhere = await EopsHeldElsewhereAsync(req.Financing, exceptCase: null, ct);
        if (heldElsewhere is not null)
            return heldElsewhere;

        var eopLines = req.EopLines?.Select(l => new RhshfEopLineInput(
            l.Commodity, l.QuantityKg, l.UnitPricePerKg, l.LineValue,
            l.Supplier, l.Product, l.UnitOfMeasurement));

        var result = RhshfCreditProfile.Create(
            submissionId: req.SubmissionId,
            programmeCode: req.Programme.Code,
            programmeName: req.Programme.Name,
            sessionCode: req.Session.Code,
            sessionName: req.Session.Name,
            facId: req.Fac.FacId,
            companyName: req.Fac.CompanyName,
            rcNumber: req.Fac.RcNumber,
            tin: req.Fac.Tin,
            boaAccountNumber: req.Fac.BoaAccountNumber,
            contactEmail: req.Fac.Contact?.Email ?? string.Empty,
            contactPhone: req.Fac.Contact?.Phone ?? string.Empty,
            state: req.Fac.State ?? string.Empty,
            lga: req.Fac.Lga ?? string.Empty,
            totalEopValue: req.TotalEopValue,
            currency: req.Currency,
            farmerCount: req.FarmerCount,
            callbackUrl: req.CallbackUrl,
            certifiedByAdmin: req.Metadata?.GetValueOrDefault("certifiedByAdmin"),
            certifiedAt: TryParseDate(req.Metadata?.GetValueOrDefault("certifiedAt")),
            rawSubmissionPayload: request.RawPayload,
            eopLines: eopLines,
            resolvedBranchId: null,
            resolvedOfficeId: null,
            financing: MapFinancing(req.Financing, req.FarmerCounts));

        if (result.IsFailure)
            return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(result.Error);

        var profile = result.Value;
        if (req.FarmerSchedule is { Count: > 0 })
        {
            var scheduled = await AddScheduleAsync(profile, req.FarmerSchedule, ct);
            if (scheduled.IsFailure)
                return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(scheduled.Error);
        }
        await ResolveBranchAsync(profile, req.Fac.BoaAccountNumber, ct);
        await _repo.AddAsync(profile, ct);
        var response = IssueTokenAndBuildResponse(profile);
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<SubmitConsolidatedEopResultDto>.Success(response);
    }

    /// <summary>The refusal when any EOP in <paramref name="financing"/> is on another live case, else null.</summary>
    private async Task<ApplicationResult<SubmitConsolidatedEopResultDto>?> EopsHeldElsewhereAsync(
        RhshfFinancingDto? financing, string? exceptCase, CancellationToken ct)
    {
        if (_eopHolders is null)
            return null;
        var eopIds = (financing?.Eops ?? []).Select(e => e?.EopId)
            .Concat((financing?.InputLines ?? []).Select(l => l?.EopId))
            .OfType<Guid>().Distinct().ToList();
        var holders = (await _eopHolders.GetLiveHoldersAsync(eopIds, ct))
            .Where(h => h.CaseReference != exceptCase).ToList();
        if (holders.Count == 0)
            return null;
        return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure(
        [
            $"{EopOnAnotherCaseError} "
            + string.Join("; ", holders.Select(h => $"{h.EopReference ?? h.EopId.ToString()} is on {h.CaseReference}"))
            + ". A case that is open or approved keeps its EOPs; a declined or cancelled one does not.",
            .. holders.Select(FormatHolder),
        ]);
    }

    /// <summary>
    /// An amendment of an existing case's EOPs (CRMSQA#3). The case takes the amended breakdown; a case
    /// in review starts a new review cycle at the stage the RH-SHF product sets (appraisal unless an
    /// administrator chose otherwise). Its open offer is superseded, its collateral is carried into the
    /// new cycle, and its farmer list follows the new EOPs. A repeat with the same submissionId is a retry.
    /// </summary>
    private async Task<ApplicationResult<SubmitConsolidatedEopResultDto>> AmendAsync(
        SubmitConsolidatedEopCommand request, CancellationToken ct)
    {
        var req = request.Request;
        var reference = req.AmendsReference!.Trim();
        static ApplicationResult<SubmitConsolidatedEopResultDto> Refused(string why)
            => ApplicationResult<SubmitConsolidatedEopResultDto>.Failure($"{AmendmentRefusedError} {why}");

        var profile = await _repo.GetByReferenceAsync(reference, ct);
        if (profile is null)
            return ApplicationResult<SubmitConsolidatedEopResultDto>.Failure($"{AmendedCaseNotFoundError} {reference}.");

        if (profile.HasAmendment(req.SubmissionId))
        {
            var retried = IssueTokenAndBuildResponse(profile);
            await _uow.SaveChangesAsync(ct);
            return ApplicationResult<SubmitConsolidatedEopResultDto>.Success(retried);
        }
        if (profile.SubmissionId == req.SubmissionId || await _repo.GetBySubmissionIdAsync(req.SubmissionId, ct) is not null)
            return Refused("an amendment needs a submissionId of its own, not one a case was submitted with.");
        if (profile.FacId != req.Fac.FacId)
            return Refused($"{reference} belongs to a different FAC.");
        if (req.Financing is null)
            return Refused("an amendment must carry the financing breakdown.");

        var heldElsewhere = await EopsHeldElsewhereAsync(req.Financing, exceptCase: profile.Reference, ct);
        if (heldElsewhere is not null)
            return heldElsewhere;

        var restartAt = _products is null
            ? CRMS.Domain.Aggregates.ProductCatalog.LoanProduct.DefaultAmendmentRestartStage
            : (await _products.GetActiveRhshfProductAsync(ct))?.EffectiveAmendmentRestartStage ?? CRMS.Domain.Aggregates.ProductCatalog.LoanProduct.DefaultAmendmentRestartStage;
        var replacedCycle = profile.CurrentCycleNumber;
        var openOffer = _offers is null || replacedCycle == 0 ? null : await _offers.GetByProfileAndCycleAsync(profile.Id, replacedCycle, ct);

        var eopLines = req.EopLines?.Select(l => new RhshfEopLineInput(
            l.Commodity, l.QuantityKg, l.UnitPricePerKg, l.LineValue,
            l.Supplier, l.Product, l.UnitOfMeasurement)).ToList();
        var amended = profile.AmendEops(
            req.SubmissionId, MapFinancing(req.Financing, req.FarmerCounts)!, req.TotalEopValue, req.FarmerCount,
            eopLines, restartAt, request.RawPayload);
        if (amended.IsFailure)
            return Refused(amended.Error);

        if (profile.CurrentCycleNumber != replacedCycle)
        {
            // The offer was made on the EOPs as they were; it can no longer be accepted or acted on.
            if (openOffer?.Status is RhshfOfferStatus.Generated or RhshfOfferStatus.AwaitingFacResponse or RhshfOfferStatus.Accepted)
                openOffer.Supersede();

            // The security has not changed: the new review starts with it on file, not re-declared.
            await RhshfCollateralCarryForward.CarryAsync(_collateral, profile.Id, replacedCycle, profile.CurrentCycleNumber, ct);
        }

        // The farmer list follows the EOPs: a new list replaces the old one; without one, farmers on an
        // EOP the case no longer has come off.
        if (req.FarmerSchedule is { Count: > 0 })
        {
            await _schedule.RemoveForProfileAsync(profile.Id, keepEopIds: null, ct);
            var scheduled = await AddScheduleAsync(profile, req.FarmerSchedule, ct);
            if (scheduled.IsFailure)
                return Refused(scheduled.Error);
        }
        else
        {
            var eopIds = profile.FinancingEops.Select(e => e.EopId)
                .Concat(profile.FinancingLines.Select(l => l.EopId))
                .OfType<Guid>().ToHashSet();
            await _schedule.RemoveForProfileAsync(profile.Id, eopIds, ct);
        }

        var response = IssueTokenAndBuildResponse(profile);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<SubmitConsolidatedEopResultDto>.Success(response);
    }

    /// <summary>Checks the farmer list against the case's own EOPs and queues its rows to be saved
    /// with the case. Refused whole if any entry is wrong.</summary>
    private async Task<CRMS.Domain.Common.Result> AddScheduleAsync(
        RhshfCreditProfile profile, List<RhshfScheduleFarmerDto> schedule, CancellationToken ct)
    {
        var knownEops = profile.FinancingEops.Select(e => e.EopId)
            .Concat(profile.FinancingLines.Select(l => l.EopId))
            .OfType<Guid>()
            .ToHashSet();
        var built = RhshfScheduleFarmer.BuildSchedule(
            profile.Id,
            schedule.Select(f => new RhshfScheduleFarmerInput(f?.EopId, f?.FarmerRef, f?.Bvn, f?.Nin, f?.Nuban)).ToList(),
            knownEops);
        if (built.IsFailure)
            return CRMS.Domain.Common.Result.Failure(built.Error);

        await _schedule.AddRangeAsync(built.Value, ct);
        return CRMS.Domain.Common.Result.Success();
    }

    /// <summary>
    /// Maps the portal's financing block, treating absence as "not sent yet" rather than as empty.
    /// <para>
    /// Amounts are carried across verbatim. The portal's spec is explicit that they must not be
    /// recomputed from quantity × unit price or rate × base: supplier-pack unit prices are rounded
    /// down to the kobo and the per-farmer charges are rounded before being multiplied out, so a
    /// recomputation lands a few kobo away from the figure the borrower signs against.
    /// </para>
    /// </summary>
    /// <param name="farmerCounts">The portal's own farmer counts, sent beside the breakdown.</param>
    public static RhshfFinancingInput? MapFinancing(RhshfFinancingDto? financing, RhshfPortalFarmerCounts? farmerCounts = null)
    {
        if (financing is null)
            return null;

        var lines = (financing.InputLines ?? [])
            .Select(l => new RhshfFinancingLineInput(
                l.EopId, l.Crop, l.Item ?? string.Empty, l.Category, l.SpecificInput, l.Supplier,
                l.QuantityPerFarmer, l.Unit, l.UnitPrice, l.Basis, l.Farmers,
                l.Amount ?? 0m, l.PackagingExcess ?? 0m,
                // Absent means financed: the programme finances everything today, and the
                // reconciliation rules would catch it at once if that stopped being true.
                l.InLoan ?? true,
                // The portal's frozen v1 names first, the earlier names as a fallback (CRMSQA#3).
                new RhshfFinancingLineDetail(
                    l.PackSizeUnit ?? l.BaseUnit, l.PackSize, l.PackUnit, l.NumberOfPacks ?? l.PackCount,
                    l.PricePerPack, l.ProcurementQuantity,
                    l.PackagingAdjustmentQuantity ?? l.PackagingExcessQuantity, l.PriceVersionId, l.SupplierProductId,
                    l.ServiceProvider?.ProviderId,
                    l.ServiceProvider?.LegalName ?? l.ServiceProvider?.RegisteredName,
                    l.ServiceProvider?.ServiceType,
                    l.ServiceProvider?.ApprovedRate ?? l.ServiceProvider?.Rate, l.ServiceProvider?.RateBasis,
                    l.ServiceProvider?.RateVersion,
                    l.ServiceProvider?.Quantity ?? l.ServiceProvider?.BillableQuantity,
                    l.ServiceProvider?.AssignmentReference ?? l.ServiceProvider?.AssignmentId,
                    l.PriceVersion,
                    l.LineId, l.SupplierCatalogueReference, l.ProviderStatus, l.ServiceInputReference,
                    l.ServiceProvider?.RegistrationReference, l.ServiceProvider?.RateId,
                    l.ServiceProvider?.AssignmentStatus)))
            .ToList();

        var charges = (financing.Charges ?? [])
            .Select(c => new RhshfFinancingChargeInput(
                c.Code ?? string.Empty, c.Label ?? string.Empty, c.Rate, c.RateBasis,
                c.Amount ?? 0m, c.InLoan ?? true))
            .ToList();

        return new RhshfFinancingInput(
            lines, charges, financing.InputsTotal, financing.PackagingExcessTotal,
            financing.ChargesTotal, financing.ApprovedEopTotal, financing.LoanAmount,
            financing.ExcludedFromLoan, MapEops(financing.Eops, financing),
            farmerCounts is { IsEmpty: false } ? farmerCounts : null);
    }

    /// <summary>The per-EOP summary. Sent from the start but not read until CRMSQA#2 — it is the only
    /// place the portal states each EOP's own farmer count, and the only source for per-EOP subtotals
    /// of the charges. Public so the startup back-fill reads stored submissions the same way.</summary>
    /// <param name="financing">The whole breakdown the EOPs came in, so each EOP's snapshot hash is
    /// checked against its own lines.</param>
    public static List<RhshfFinancingEopInput>? MapEops(List<RhshfFinancingEopDto>? eops, RhshfFinancingDto financing) =>
        eops?.Select(e => new RhshfFinancingEopInput(
                e.EopId, e.Crop, e.State, e.Farmers, e.Inputs ?? 0m, e.PackagingExcess ?? 0m,
                e.Insurance ?? 0m, e.WorkingCapital ?? 0m, e.TechServicesFee ?? 0m,
                e.ApprovedTotal ?? 0m, e.LoanAmount ?? 0m,
                e.EopReference, e.BoaApprovalDate ?? e.ApprovedAt, e.Revision, e.SnapshotHash,
                e.SnapshotHashScheme, e.SnapshotHashV2, e.SnapshotHashV2Scheme,
                RhshfEopSnapshotHash.Check(financing, e)))
            .ToList();

    /// <summary>Best-effort branch resolution (design doc §3.1) — mirrors the algorithm
    /// NampWebhookController uses (BOA account -> Fineract client -> office -> CRMS branch), calling
    /// the same generic IFineractDirectService/ILocationRepository directly. Unlike NAMP's webhook,
    /// a failure here does NOT fail the submission — it would put a live external round-trip in the
    /// portal-facing endpoint's critical path for something only needed later, for staff queue
    /// routing (Phase 4). BranchResolutionNote records why, for manual follow-up.</summary>
    private async Task ResolveBranchAsync(RhshfCreditProfile profile, string boaAccountNumber, CancellationToken ct)
    {
        var accountResult = await _fineract.GetNampBoaAccountAsync(boaAccountNumber, ct);
        if (accountResult.IsFailure)
        {
            profile.ResolveBranch(null, null, $"Could not verify BOA account: {accountResult.Error}");
            return;
        }

        var clientResult = await _fineract.GetClientByIdAsync(accountResult.Value.ClientId, ct);
        if (clientResult.IsFailure)
        {
            profile.ResolveBranch(null, null, $"Could not retrieve branch: {clientResult.Error}");
            return;
        }

        var branch = await _locationRepo.GetBranchByNameAsync(clientResult.Value.OfficeName, ct);
        if (branch is null)
        {
            profile.ResolveBranch(null, null,
                $"BOA account belongs to core banking office '{clientResult.Value.OfficeName}' which does not match any active CRMS branch.");
            return;
        }

        profile.ResolveBranch(branch.Id, branch.ParentLocationId, null);
    }

    private SubmitConsolidatedEopResultDto IssueTokenAndBuildResponse(RhshfCreditProfile profile)
    {
        var issued = _tokenService.IssueToken(profile.Id, profile.Reference, profile.FacId, profile.ProgrammeCode);
        profile.IssueToken(issued.Jti, DateTime.UtcNow, issued.ExpiresAt);

        return new SubmitConsolidatedEopResultDto(
            Reference: profile.Reference,
            Token: issued.Token,
            ProfilingUrl: issued.ProfilingUrl,
            TokenExpiresAt: issued.ExpiresAt,
            Status: profile.Status.ToWireFormat());
    }

    private static DateTime? TryParseDate(string? value)
        => DateTime.TryParse(value, out var parsed) ? parsed : null;
}
