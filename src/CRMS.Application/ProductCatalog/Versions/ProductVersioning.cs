using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.ProductCatalog.Versions;

// Admin > Product Versions (CRMS-LR-002, CRMSQA#6). Every change is proposed by one person and approved
// by a different one, read by user id; holding System Administrator does not let anyone approve their own.

internal static class ProductClock
{
    /// <summary>The bank day (West Africa Time) for contractual dates.</summary>
    public static DateOnly Today(TimeProvider? clock) => CreditFacility.BankDate((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
}

// ── Read model ───────────────────────────────────────────────────────────────────────────────────

public record ProductVersionDto(
    Guid Id, Guid LoanProductId, string ProductCode, int VersionNumber, int? BasedOnVersionNumber, string Status,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool InForceToday, string Category, List<string> EligibleBorrowerTypes,
    List<string> RepaymentChannels, string Currency, decimal MinAmount, decimal MaxAmount, int MinTenorMonths, int MaxTenorMonths,
    int GraceMonths, string? InterestPolicy, string? RepaymentPolicy, string? GracePolicy, string? FeePolicy, string? CollateralPolicy,
    string? DisbursementPolicy, string ApprovalReference, string Reason, int CbsProductId, string CbsTermsFingerprint,
    DateTime CbsTermsReadAt, List<string> CbsTerms, Guid MakerUserId, string MakerName, DateTime? SubmittedAt, string? CheckerName,
    DateTime? DecidedAt, string? RejectionReason, int? SupersededByVersion, DateOnly? PendingRetireFrom, string? PendingRetirementReason,
    Guid? RetirementRequestedByUserId, string? RetirementRequestedByName, DateOnly? RetiredFrom, string? RetiredByName, int Revision);

public record ProgrammeMappingDto(
    Guid Id, string ProgrammeCode, Guid LoanProductId, string ProductCode, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Status,
    bool InForceToday, string ApprovalReference, string Reason, Guid MakerUserId, string MakerName, string? CheckerName,
    DateTime? DecidedAt, string? RejectionReason, DateOnly? PendingEndDate, string? PendingEndReason, Guid? EndRequestedByUserId,
    string? EndRequestedByName, int Revision);

public record ProductTermsExceptionDto(
    Guid Id, string ProductCode, int VersionNumber, int CbsProductId, string Differences, string DetectedDuring, string Status,
    DateTime FirstSeenAt, DateTime LastSeenAt, int Occurrences);

public record ProductConfigurationChangeDto(
    string ProductCode, string SubjectType, int? VersionNumber, string? ProgrammeCode, string Action, string ActorName,
    DateTime OccurredAt, string? Detail);

public record ProductRegisterEntryDto(
    Guid ProductId, string Code, string Name, string Segment, string ProductStatus, int? CbsProductId, bool VersioningOn,
    ProductVersionDto? InForce, List<ProductVersionDto> Versions, List<ProgrammeMappingDto> Mappings,
    List<ProductTermsExceptionDto> OpenExceptions, List<ProductConfigurationChangeDto> History);

public record ProductRegisterView(DateOnly Today, List<ProductRegisterEntryDto> Products, List<string> Categories,
    List<string> BorrowerTypes, List<string> RepaymentChannels);

public record GetProductRegisterQuery(Guid? ProductId = null, int HistoryRows = 50) : IRequest<ApplicationResult<ProductRegisterView>>;

public class GetProductRegisterHandler : IRequestHandler<GetProductRegisterQuery, ApplicationResult<ProductRegisterView>>
{
    private readonly ILoanProductRepository _products;
    private readonly IProductConfigurationRepository _config;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public GetProductRegisterHandler(ILoanProductRepository products, IProductConfigurationRepository config, IFinancialSwitches switches,
        TimeProvider? clock = null)
    {
        _products = products;
        _config = config;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult<ProductRegisterView>> Handle(GetProductRegisterQuery request, CancellationToken ct = default)
    {
        var today = ProductClock.Today(_clock);
        var products = (await _products.GetAllAsync(ct))
            .Where(p => request.ProductId is null || p.Id == request.ProductId)
            .OrderBy(p => p.Code).ToList();
        var mappings = await _config.GetMappingsAsync(null, ct);
        var exceptions = await _config.GetOpenExceptionsAsync(request.ProductId, ct);

        var entries = new List<ProductRegisterEntryDto>();
        // Sequential on purpose: one DbContext.
        foreach (var p in products)
        {
            var versions = await _config.GetVersionsAsync(p.Id, ct);
            var history = await _config.GetChangesAsync(p.Id, request.HistoryRows, ct);
            var inForce = ProductVersionRules.InForce(versions, today);
            var on = await _switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled, null, p.Code, ct);
            entries.Add(new ProductRegisterEntryDto(
                p.Id, p.Code, p.Name, p.Type.ToString(), p.Status.ToString(), p.FineractProductId, on,
                inForce.IsSuccess && inForce.Value is { } v ? ProductVersionMapper.ToDto(v, today) : null,
                versions.Select(x => ProductVersionMapper.ToDto(x, today)).ToList(),
                mappings.Where(m => m.LoanProductId == p.Id).OrderBy(m => m.ProgrammeCode).ThenByDescending(m => m.EffectiveFrom)
                    .Select(m => ProductVersionMapper.ToDto(m, today)).ToList(),
                exceptions.Where(e => e.LoanProductId == p.Id).Select(ProductVersionMapper.ToDto).ToList(),
                history.Select(ProductVersionMapper.ToDto).ToList()));
        }

        return ApplicationResult<ProductRegisterView>.Success(new ProductRegisterView(today, entries,
            Enum.GetNames<ProductCategory>().ToList(),
            Enum.GetNames<FacilityBorrowerType>().ToList(),
            ProductVersionRules.PermittedChannels.Select(c => c.ToString()).ToList()));
    }
}

public static class ProductVersionMapper
{
    public static ProductVersionDto ToDto(LoanProductVersion v, DateOnly today)
    {
        var cbs = v.CoreBankingTerms;
        var terms = cbs is null ? [] : new List<string>
        {
            $"Core banking product {cbs.CbsProductId} ({cbs.Currency})",
            $"Principal {cbs.MinPrincipal:N2} to {cbs.MaxPrincipal:N2}",
            $"Interest {cbs.AnnualInterestRate:0.######}% a year ({cbs.InterestType}, {cbs.Amortization})",
            $"{cbs.DefaultNumberOfRepayments} repayment(s) every {cbs.RepaymentEvery} {cbs.RepaymentFrequency}",
            $"Repayment order strategy {cbs.TransactionProcessingStrategyId}",
            cbs.Charges.Count == 0 ? "No charges" : "Charges: " + string.Join("; ", cbs.Charges.Select(c => $"{c.Name} {c.Amount:0.######} {c.CalculationType}")),
        };
        return new ProductVersionDto(
            v.Id, v.LoanProductId, v.ProductCode, v.VersionNumber, v.BasedOnVersionNumber, v.Status.ToString(),
            v.EffectiveFrom, v.EffectiveTo, v.CoversDate(today), v.Category.ToString(),
            v.BorrowerTypes.Select(b => b.ToString()).ToList(), v.Channels.Select(c => c.ToString()).ToList(),
            v.Currency, v.MinAmount, v.MaxAmount, v.MinTenorMonths, v.MaxTenorMonths, v.GraceMonths,
            v.InterestPolicy, v.RepaymentPolicy, v.GracePolicy, v.FeePolicy, v.CollateralPolicy, v.DisbursementPolicy,
            v.ApprovalReference, v.Reason, v.CbsProductId, v.CbsTermsFingerprint, v.CbsTermsReadAt, terms,
            v.MakerUserId, v.MakerName, v.SubmittedAt, v.CheckerName, v.DecidedAt, v.RejectionReason, v.SupersededByVersion,
            v.PendingRetireFrom, v.PendingRetirementReason, v.RetirementRequestedByUserId, v.RetirementRequestedByName,
            v.RetiredFrom, v.RetiredByName, v.Revision);
    }

    public static ProgrammeMappingDto ToDto(ProgrammeProductMapping m, DateOnly today) => new(
        m.Id, m.ProgrammeCode, m.LoanProductId, m.ProductCode, m.EffectiveFrom, m.EffectiveTo, m.Status.ToString(), m.CoversDate(today),
        m.ApprovalReference, m.Reason, m.MakerUserId, m.MakerName, m.CheckerName, m.DecidedAt, m.RejectionReason,
        m.PendingEndDate, m.PendingEndReason, m.EndRequestedByUserId, m.EndRequestedByName, m.Revision);

    public static ProductTermsExceptionDto ToDto(ProductTermsException e) => new(
        e.Id, e.ProductCode, e.VersionNumber, e.CbsProductId, e.Differences, e.DetectedDuring, e.Status.ToString(),
        e.FirstSeenAt, e.LastSeenAt, e.Occurrences);

    public static ProductConfigurationChangeDto ToDto(ProductConfigurationChange c) => new(
        c.ProductCode, c.SubjectType, c.VersionNumber, c.ProgrammeCode, c.Action.ToString(), c.ActorName, c.OccurredAt, c.Detail);
}

// ── Versions: propose, submit, approve, reject ───────────────────────────────────────────────────

/// <summary>The maker step. Reads the product's terms from core banking now and keeps them with the draft.</summary>
public record ProposeProductVersionCommand(
    Guid ProductId,
    ProductCategory Category,
    IReadOnlyCollection<FacilityBorrowerType> EligibleBorrowerTypes,
    IReadOnlyCollection<RepaymentChannel> RepaymentChannels,
    string Currency,
    decimal MinAmount,
    decimal MaxAmount,
    int MinTenorMonths,
    int MaxTenorMonths,
    int GraceMonths,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ApprovalReference,
    string Reason,
    Guid UserId,
    string UserName,
    string? InterestPolicy = null,
    string? RepaymentPolicy = null,
    string? GracePolicy = null,
    string? FeePolicy = null,
    string? CollateralPolicy = null,
    string? DisbursementPolicy = null,
    bool SubmitNow = true,
    string? IpAddress = null) : IRequest<ApplicationResult<Guid>>;

public class ProposeProductVersionHandler : IRequestHandler<ProposeProductVersionCommand, ApplicationResult<Guid>>
{
    private readonly ILoanProductRepository _products;
    private readonly IProductConfigurationRepository _config;
    private readonly IFineractDirectService _fineract;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;
    private readonly TimeProvider? _clock;

    public ProposeProductVersionHandler(ILoanProductRepository products, IProductConfigurationRepository config,
        IFineractDirectService fineract, IRoleRepository roles, AuditService audit, TimeProvider? clock = null)
    {
        _products = products;
        _config = config;
        _fineract = fineract;
        _roles = roles;
        _audit = audit;
        _clock = clock;
    }

    public async Task<ApplicationResult<Guid>> Handle(ProposeProductVersionCommand request, CancellationToken ct = default)
    {
        var product = await _products.GetByIdAsync(request.ProductId, ct);
        if (product is null)
            return ApplicationResult<Guid>.Failure("Product not found.");
        if (product.FineractProductId is not { } cbsId || cbsId <= 0)
            return ApplicationResult<Guid>.Failure("Link the product to its core banking product first; a version records core banking's terms.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        if (!FinancialControlRoles.CanControl(roles))
            return ApplicationResult<Guid>.Failure("Only a system administrator or a risk manager can propose a product version.");

        var versions = await _config.GetVersionsAsync(product.Id, ct);
        if (versions.Any(v => v.IsOpen))
            return ApplicationResult<Guid>.Failure("A version of this product is already waiting. Approve or reject it first.");

        var today = ProductClock.Today(_clock);
        var overlap = ProductVersionRules.CheckOverlap(request.EffectiveFrom, request.EffectiveTo, versions, today);
        if (overlap.IsFailure)
            return ApplicationResult<Guid>.Failure(overlap.Error);

        var read = await _fineract.GetLoanProductAsync(cbsId, ct);
        if (read.IsFailure)
            return ApplicationResult<Guid>.Failure($"Core banking's product {cbsId} could not be read: {read.Error}");
        var snapshot = ProductTermsSnapshot.From(read.Value);

        var terms = new ProductVersionTerms(request.Category, request.EligibleBorrowerTypes, request.RepaymentChannels,
            request.Currency, request.MinAmount, request.MaxAmount, request.MinTenorMonths, request.MaxTenorMonths, request.GraceMonths,
            request.EffectiveFrom, request.EffectiveTo, request.ApprovalReference, request.InterestPolicy, request.RepaymentPolicy,
            request.GracePolicy, request.FeePolicy, request.CollateralPolicy, request.DisbursementPolicy);
        var active = versions.FirstOrDefault(v => v.Status == ProductVersionStatus.Active);
        var next = Math.Max(await _config.GetMaxVersionNumberAsync(product.Id, ct), versions.Select(v => v.VersionNumber).DefaultIfEmpty(0).Max()) + 1;
        var draft = LoanProductVersion.Draft(product, next, active?.VersionNumber, terms, snapshot,
            (_clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, request.Reason, request.UserId, request.UserName, roles, today);
        if (draft.IsFailure)
            return ApplicationResult<Guid>.Failure(draft.Error);

        var version = draft.Value;
        await _config.AddVersionAsync(version, ct);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.VersionDrafted,
            request.UserId, request.UserName, request.Reason), ct);
        if (request.SubmitNow)
        {
            var submitted = version.Submit(request.UserId);
            if (submitted.IsFailure)
                return ApplicationResult<Guid>.Failure(submitted.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.VersionSubmitted,
                request.UserId, request.UserName), ct);
        }

        // (product, version number) and the one-open-change index stop two makers at once (SEC-09).
        if (!await _config.TrySaveAsync(ct))
            return ApplicationResult<Guid>.Failure("Someone else proposed a version of this product at the same moment. Reload and check it.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Proposed product {product.Code} version {next}.", nameof(LoanProductVersion), version.Id, $"{product.Code} v{next}",
            request.UserId, request.UserName, string.Join(",", roles), request.IpAddress,
            oldValues: active is null ? null : new { active.VersionNumber, active.CbsTermsFingerprint },
            newValues: new { version.VersionNumber, version.EffectiveFrom, version.EffectiveTo, version.CbsTermsFingerprint, request.Reason }, ct: ct);
        return ApplicationResult<Guid>.Success(version.Id);
    }
}

public record SubmitProductVersionCommand(Guid VersionId, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class SubmitProductVersionHandler : IRequestHandler<SubmitProductVersionCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;

    public SubmitProductVersionHandler(IProductConfigurationRepository config) => _config = config;

    public async Task<ApplicationResult> Handle(SubmitProductVersionCommand request, CancellationToken ct = default)
    {
        var version = await _config.GetVersionAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");
        var result = version.Submit(request.UserId);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.VersionSubmitted,
            request.UserId, request.UserName), ct);
        return await _config.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this version a moment ago. Reload and check it.");
    }
}

/// <summary>
/// The checker step. Refused while ProductVersioningEnabled is off (CP-25), by the maker (CP-03, SEC-05),
/// without a checker role (CP-02, SEC-04), on a stale draft (SEC-08: another version approved since, or core
/// banking's product changed since it was read), or when a second approval already landed (CP-19).
/// </summary>
public record ApproveProductVersionCommand(Guid VersionId, Guid UserId, string UserName, int? ExpectedRevision = null, string? IpAddress = null)
    : IRequest<ApplicationResult>;

public class ApproveProductVersionHandler : IRequestHandler<ApproveProductVersionCommand, ApplicationResult>
{
    private readonly ILoanProductRepository _products;
    private readonly IProductConfigurationRepository _config;
    private readonly IFineractDirectService _fineract;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly AuditService _audit;
    private readonly TimeProvider? _clock;

    public ApproveProductVersionHandler(ILoanProductRepository products, IProductConfigurationRepository config,
        IFineractDirectService fineract, IRoleRepository roles, IFinancialSwitches switches, AuditService audit, TimeProvider? clock = null)
    {
        _products = products;
        _config = config;
        _fineract = fineract;
        _roles = roles;
        _switches = switches;
        _audit = audit;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(ApproveProductVersionCommand request, CancellationToken ct = default)
    {
        var version = await _config.GetVersionAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");
        if (version.IsApproved)
            return ApplicationResult.Failure($"Version {version.VersionNumber} has already been approved.");

        if (!await _switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled, null, version.ProductCode, ct))
            return ApplicationResult.Failure(
                "Product versioning is off for this product, so no version can be approved. Turn on \"Product versions and programme " +
                "mappings\" in Admin > Financial Controls (two people) first.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var today = ProductClock.Today(_clock);

        var active = await _config.GetActiveVersionAsync(version.LoanProductId, ct);
        if (active is not null && active.Id != version.Id && active.VersionNumber != version.BasedOnVersionNumber)
            return ApplicationResult.Failure(
                $"Version {active.VersionNumber} was approved after this draft was written, so this draft was judged against old terms. " +
                "Reject it and propose it again.");
        if (active is null && version.BasedOnVersionNumber is not null)
            return ApplicationResult.Failure("The version this draft was based on is no longer active. Reject it and propose it again.");

        // The range is checked again: another version may have been approved since the draft.
        var others = (await _config.GetVersionsAsync(version.LoanProductId, ct)).Where(v => v.Id != version.Id);
        var overlap = ProductVersionRules.CheckOverlap(version.EffectiveFrom, version.EffectiveTo, others, today);
        if (overlap.IsFailure)
            return ApplicationResult.Failure(overlap.Error);

        // SEC-08: the checker approves the terms core banking holds now, not the ones it held when the draft was written.
        var read = await _fineract.GetLoanProductAsync(version.CbsProductId, ct);
        if (read.IsFailure)
            return ApplicationResult.Failure($"Core banking's product could not be read to confirm the terms: {read.Error}");
        var now = ProductTermsSnapshot.From(read.Value);
        if (now.Fingerprint() != version.CbsTermsFingerprint)
            return ApplicationResult.Failure(
                "Core banking's product has changed since this version was drafted: " +
                string.Join("; ", version.CoreBankingTerms is { } was ? ProductTermsSnapshot.Differences(was, now) : []) +
                ". Reject it and propose it again so the terms approved are the ones core banking books.");

        var approved = version.Approve(request.UserId, request.UserName, roles, today, request.ExpectedRevision);
        if (approved.IsFailure)
            return ApplicationResult.Failure(approved.Error);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.VersionApproved,
            request.UserId, request.UserName), ct);

        if (active is not null && active.Id != version.Id)
        {
            var superseded = active.Supersede(version.VersionNumber, version.EffectiveFrom);
            if (superseded.IsFailure)
                return ApplicationResult.Failure(superseded.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(active, ProductConfigurationChangeAction.VersionSuperseded,
                request.UserId, request.UserName, $"In force until {active.EffectiveTo:dd MMM yyyy}; replaced by version {version.VersionNumber}."), ct);
        }

        // An exception opened because core banking moved to exactly these terms is answered by this version.
        foreach (var e in await _config.GetOpenExceptionsAsync(version.LoanProductId, ct))
        {
            if (e.ActualFingerprint != version.CbsTermsFingerprint) continue;
            e.Clear();
            await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.CoreBankingDifferenceCleared,
                request.UserId, request.UserName, $"Version {version.VersionNumber} carries core banking's terms."), ct);
        }

        // Saving the old Active row in the same save is what makes two racing approvals safe: both change
        // that row and its revision lets only one through; the Active-marker index backs it in the database.
        if (!await _config.TrySaveAsync(ct))
            return ApplicationResult.Failure("This product was changed by someone else a moment ago. Reload to see it as it is now.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Approved product {version.ProductCode} version {version.VersionNumber}.", nameof(LoanProductVersion), version.Id,
            $"{version.ProductCode} v{version.VersionNumber}", request.UserId, request.UserName, string.Join(",", roles), request.IpAddress,
            oldValues: active is null ? null : new { active.VersionNumber, active.EffectiveTo },
            newValues: new { version.VersionNumber, version.EffectiveFrom, version.MakerName, version.CbsTermsFingerprint }, ct: ct);
        return ApplicationResult.Success();
    }
}

public record RejectProductVersionCommand(Guid VersionId, Guid UserId, string UserName, string Reason) : IRequest<ApplicationResult>;

public class RejectProductVersionHandler : IRequestHandler<RejectProductVersionCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;

    public RejectProductVersionHandler(IProductConfigurationRepository config, IRoleRepository roles)
    {
        _config = config;
        _roles = roles;
    }

    public async Task<ApplicationResult> Handle(RejectProductVersionCommand request, CancellationToken ct = default)
    {
        var version = await _config.GetVersionAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = version.Reject(request.UserId, request.UserName, roles, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.VersionRejected,
            request.UserId, request.UserName, request.Reason), ct);
        return await _config.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this version a moment ago. Reload and check it.");
    }
}

// ── Retirement ───────────────────────────────────────────────────────────────────────────────────

public record RequestProductRetirementCommand(Guid ProductId, DateOnly RetireFrom, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

public class RequestProductRetirementHandler : IRequestHandler<RequestProductRetirementCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider? _clock;

    public RequestProductRetirementHandler(IProductConfigurationRepository config, IRoleRepository roles, TimeProvider? clock = null)
    {
        _config = config;
        _roles = roles;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(RequestProductRetirementCommand request, CancellationToken ct = default)
    {
        var active = await _config.GetActiveVersionAsync(request.ProductId, ct);
        if (active is null)
            return ApplicationResult.Failure("The product has no active version to retire.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = active.RequestRetirement(request.RetireFrom, request.Reason, request.UserId, request.UserName, roles, ProductClock.Today(_clock));
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(active, ProductConfigurationChangeAction.RetirementRequested,
            request.UserId, request.UserName, $"From {request.RetireFrom:dd MMM yyyy}: {request.Reason}"), ct);
        return await _config.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this product a moment ago. Reload and check it.");
    }
}

public record DecideProductRetirementCommand(Guid ProductId, bool Approve, string? Reason, Guid UserId, string UserName,
    int? ExpectedRevision = null) : IRequest<ApplicationResult>;

public class DecideProductRetirementHandler : IRequestHandler<DecideProductRetirementCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly AuditService _audit;
    private readonly TimeProvider? _clock;

    public DecideProductRetirementHandler(IProductConfigurationRepository config, IRoleRepository roles, IFinancialSwitches switches,
        AuditService audit, TimeProvider? clock = null)
    {
        _config = config;
        _roles = roles;
        _switches = switches;
        _audit = audit;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(DecideProductRetirementCommand request, CancellationToken ct = default)
    {
        var active = await _config.GetActiveVersionAsync(request.ProductId, ct);
        if (active is null || !active.HasPendingRetirement)
            return ApplicationResult.Failure("There is no retirement waiting for approval.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();

        if (request.Approve)
        {
            if (!await _switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled, null, active.ProductCode, ct))
                return ApplicationResult.Failure("Product versioning is off for this product, so a retirement cannot be approved.");
            var result = active.ApproveRetirement(request.UserId, request.UserName, roles, ProductClock.Today(_clock), request.ExpectedRevision);
            if (result.IsFailure)
                return ApplicationResult.Failure(result.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(active, ProductConfigurationChangeAction.RetirementApproved,
                request.UserId, request.UserName, $"No new offers or bookings from {active.RetiredFrom:dd MMM yyyy}."), ct);
        }
        else
        {
            var result = active.RejectRetirement(request.UserId, roles, request.Reason ?? string.Empty);
            if (result.IsFailure)
                return ApplicationResult.Failure(result.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(active, ProductConfigurationChangeAction.RetirementRejected,
                request.UserId, request.UserName, request.Reason), ct);
        }

        if (!await _config.TrySaveAsync(ct))
            return ApplicationResult.Failure("Someone else changed this product a moment ago. Reload and check it.");
        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"{(request.Approve ? "Approved" : "Rejected")} retirement of product {active.ProductCode}.", nameof(LoanProductVersion), active.Id,
            $"{active.ProductCode} v{active.VersionNumber}", request.UserId, request.UserName, string.Join(",", roles),
            newValues: new { active.RetiredFrom, request.Reason }, ct: ct);
        return ApplicationResult.Success();
    }
}

// ── Programme mappings ───────────────────────────────────────────────────────────────────────────

public record ProposeProgrammeMappingCommand(string ProgrammeCode, Guid ProductId, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string ApprovalReference, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<Guid>>;

public class ProposeProgrammeMappingHandler : IRequestHandler<ProposeProgrammeMappingCommand, ApplicationResult<Guid>>
{
    private readonly ILoanProductRepository _products;
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider? _clock;

    public ProposeProgrammeMappingHandler(ILoanProductRepository products, IProductConfigurationRepository config, IRoleRepository roles,
        TimeProvider? clock = null)
    {
        _products = products;
        _config = config;
        _roles = roles;
        _clock = clock;
    }

    public async Task<ApplicationResult<Guid>> Handle(ProposeProgrammeMappingCommand request, CancellationToken ct = default)
    {
        var product = await _products.GetByIdAsync(request.ProductId, ct);
        if (product is null)
            return ApplicationResult<Guid>.Failure("Product not found.");
        var code = ProgrammeProductMapping.NormaliseProgramme(request.ProgrammeCode);
        var existing = (await _config.GetMappingsAsync(code, ct)).Where(m => m.LoanProductId == product.Id).ToList();
        if (existing.Any(m => m.Status == ProgrammeProductMappingStatus.PendingApproval || m.PendingEndDate is not null))
            return ApplicationResult<Guid>.Failure("A change to this programme's use of the product is already waiting. Approve or reject it first.");
        var clash = existing.FirstOrDefault(m => m.Status is ProgrammeProductMappingStatus.Active or ProgrammeProductMappingStatus.Ended
                                                 && m.Overlaps(request.EffectiveFrom, request.EffectiveTo));
        if (clash is not null)
            return ApplicationResult<Guid>.Failure(
                $"Programme {code} already uses {product.Code} from {clash.EffectiveFrom:dd MMM yyyy}" +
                (clash.EffectiveTo is { } t ? $" to {t:dd MMM yyyy}" : "") + ". Mappings for the same programme and product cannot overlap.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var proposed = ProgrammeProductMapping.Propose(code, product, request.EffectiveFrom, request.EffectiveTo, request.ApprovalReference,
            request.Reason, request.UserId, request.UserName, roles, ProductClock.Today(_clock));
        if (proposed.IsFailure)
            return ApplicationResult<Guid>.Failure(proposed.Error);

        await _config.AddMappingAsync(proposed.Value, ct);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(proposed.Value, ProductConfigurationChangeAction.MappingProposed,
            request.UserId, request.UserName, request.Reason), ct);
        return await _config.TrySaveAsync(ct)
            ? ApplicationResult<Guid>.Success(proposed.Value.Id)
            : ApplicationResult<Guid>.Failure("Someone else proposed the same mapping at the same moment. Reload and check it.");
    }
}

public record RequestProgrammeMappingEndCommand(Guid MappingId, DateOnly LastDay, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

public class RequestProgrammeMappingEndHandler : IRequestHandler<RequestProgrammeMappingEndCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider? _clock;

    public RequestProgrammeMappingEndHandler(IProductConfigurationRepository config, IRoleRepository roles, TimeProvider? clock = null)
    {
        _config = config;
        _roles = roles;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(RequestProgrammeMappingEndCommand request, CancellationToken ct = default)
    {
        var mapping = await _config.GetMappingAsync(request.MappingId, ct);
        if (mapping is null)
            return ApplicationResult.Failure("Mapping not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = mapping.RequestEnd(request.LastDay, request.Reason, request.UserId, request.UserName, roles, ProductClock.Today(_clock));
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);
        await _config.AddChangeAsync(ProductConfigurationChange.Of(mapping, ProductConfigurationChangeAction.MappingEndRequested,
            request.UserId, request.UserName, $"Last day {request.LastDay:dd MMM yyyy}: {request.Reason}"), ct);
        return await _config.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this mapping a moment ago. Reload and check it.");
    }
}

public record DecideProgrammeMappingCommand(Guid MappingId, bool Approve, string? Reason, Guid UserId, string UserName,
    int? ExpectedRevision = null) : IRequest<ApplicationResult>;

public class DecideProgrammeMappingHandler : IRequestHandler<DecideProgrammeMappingCommand, ApplicationResult>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public DecideProgrammeMappingHandler(IProductConfigurationRepository config, IRoleRepository roles, IFinancialSwitches switches,
        TimeProvider? clock = null)
    {
        _config = config;
        _roles = roles;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(DecideProgrammeMappingCommand request, CancellationToken ct = default)
    {
        var mapping = await _config.GetMappingAsync(request.MappingId, ct);
        if (mapping is null)
            return ApplicationResult.Failure("Mapping not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var ending = mapping.PendingEndDate is not null;

        if (request.Approve)
        {
            if (!await _switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled, mapping.ProgrammeCode, mapping.ProductCode, ct))
                return ApplicationResult.Failure("Product versioning is off for this product, so no mapping change can be approved.");
            if (!ending)
            {
                var clash = (await _config.GetMappingsAsync(mapping.ProgrammeCode, ct))
                    .FirstOrDefault(m => m.Id != mapping.Id && m.LoanProductId == mapping.LoanProductId
                                         && m.Status is ProgrammeProductMappingStatus.Active or ProgrammeProductMappingStatus.Ended
                                         && m.Overlaps(mapping.EffectiveFrom, mapping.EffectiveTo));
                if (clash is not null)
                    return ApplicationResult.Failure("Another mapping for this programme and product now covers some of these dates. Reject this one.");
            }
            var result = mapping.Approve(request.UserId, request.UserName, roles, ProductClock.Today(_clock), request.ExpectedRevision);
            if (result.IsFailure)
                return ApplicationResult.Failure(result.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(mapping,
                ending ? ProductConfigurationChangeAction.MappingEnded : ProductConfigurationChangeAction.MappingApproved,
                request.UserId, request.UserName), ct);
        }
        else
        {
            var result = mapping.Reject(request.UserId, request.UserName, roles, request.Reason ?? string.Empty);
            if (result.IsFailure)
                return ApplicationResult.Failure(result.Error);
            await _config.AddChangeAsync(ProductConfigurationChange.Of(mapping,
                ending ? ProductConfigurationChangeAction.MappingEndRejected : ProductConfigurationChangeAction.MappingRejected,
                request.UserId, request.UserName, request.Reason), ct);
        }

        return await _config.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this mapping a moment ago. Reload and check it.");
    }
}

// ── Core banking difference check ────────────────────────────────────────────────────────────────

public record ProductTermsCheckResult(int VersionsChecked, int Matching, int Different, int Unreadable, List<string> Notes);

/// <summary>
/// Compares every version in force today with core banking's product as it is now. A difference opens
/// (or counts again) a product terms exception; a version that matches again clears its open ones.
/// Nothing is changed in core banking or in the version.
/// </summary>
public record CheckProductTermsCommand(Guid? ProductId = null) : IRequest<ApplicationResult<ProductTermsCheckResult>>;

public class CheckProductTermsHandler : IRequestHandler<CheckProductTermsCommand, ApplicationResult<ProductTermsCheckResult>>
{
    private readonly IProductConfigurationRepository _config;
    private readonly IFineractDirectService _fineract;
    private readonly ILogger<CheckProductTermsHandler> _logger;
    private readonly TimeProvider? _clock;

    public CheckProductTermsHandler(IProductConfigurationRepository config, IFineractDirectService fineract,
        ILogger<CheckProductTermsHandler> logger, TimeProvider? clock = null)
    {
        _config = config;
        _fineract = fineract;
        _logger = logger;
        _clock = clock;
    }

    public async Task<ApplicationResult<ProductTermsCheckResult>> Handle(CheckProductTermsCommand request, CancellationToken ct = default)
    {
        var today = ProductClock.Today(_clock);
        var inForce = (await _config.GetApprovedVersionsAsync(ct))
            .Where(v => (request.ProductId is null || v.LoanProductId == request.ProductId) && v.CoversDate(today))
            .ToList();
        int matching = 0, different = 0, unreadable = 0;
        var notes = new List<string>();
        foreach (var version in inForce)
        {
            var read = await _fineract.GetLoanProductAsync(version.CbsProductId, ct);
            if (read.IsFailure)
            {
                unreadable++;
                notes.Add($"{version.ProductCode} v{version.VersionNumber}: core banking could not be read ({read.Error}).");
                continue;
            }
            var actual = ProductTermsSnapshot.From(read.Value);
            if (actual.Fingerprint() == version.CbsTermsFingerprint)
            {
                matching++;
                var cleared = false;
                foreach (var e in (await _config.GetOpenExceptionsAsync(version.LoanProductId, ct)).Where(e => e.LoanProductVersionId == version.Id))
                {
                    e.Clear();
                    cleared = true;
                }
                if (cleared)
                {
                    await _config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.CoreBankingDifferenceCleared,
                        null, "System", "Core banking matches the version again."), ct);
                    await _config.TrySaveAsync(ct);
                }
                continue;
            }

            different++;
            var expected = version.CoreBankingTerms;
            var differences = expected is null ? ["The version's recorded terms could not be read."] : ProductTermsSnapshot.Differences(expected, actual);
            notes.Add($"{version.ProductCode} v{version.VersionNumber}: {string.Join("; ", differences)}");
            await ProductTermsDifferences.RecordAsync(_config, version, actual, differences, "Check", _logger, ct);
        }
        return ApplicationResult<ProductTermsCheckResult>.Success(new ProductTermsCheckResult(inForce.Count, matching, different, unreadable, notes));
    }
}

/// <summary>
/// Whether direct edits to a product's own terms are closed because the product is under versioning
/// (CRMS-LR-002: maker-checker on any change). The product's code is the switch scope.
/// </summary>
public static class ProductDirectEdits
{
    public const string Refusal =
        "This product's terms are under version control. Propose a new version in Admin > Product Versions; a second person approves it.";

    public static async Task<bool> ClosedAsync(IFinancialSwitches? switches, string productCode, CancellationToken ct) =>
        switches is not null && await switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled, null, productCode, ct);
}
