using System.Text.Json;
using CRMS.Application.Billing;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

// ── CAC fetch ──────────────────────────────────────────────────────────────

/// <summary>Pulls the FAC's company profile and director list from SmartComply's CAC lookup.
/// Mirrors FetchNampCacDetailsCommand — same cost guard (don't re-bill unless explicitly
/// refreshing) and same prune-CAC-but-keep-manual semantics. Not wired to any page: on RH-SHF the
/// Directors-tab cross-check (RunRhshfDirectorCrossCheckCommand) is the path that fills the company
/// profile, from the same billed call it already makes.</summary>
public record FetchRhshfCacDetailsCommand(string Reference, Guid UserId, bool ForceRefresh = false)
    : IRequest<ApplicationResult>;

public class FetchRhshfCacDetailsHandler : IRequestHandler<FetchRhshfCacDetailsCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly ISmartComplyProvider _smartComply;
    private readonly IUnitOfWork _uow;

    public FetchRhshfCacDetailsHandler(
        IRhshfCreditProfileRepository repo, ISmartComplyProvider smartComply, IUnitOfWork uow)
    {
        _repo = repo;
        _smartComply = smartComply;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(FetchRhshfCacDetailsCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");
        using var _billing = BillingContext.Begin(BillingFlow.Rhshf, profile.Id, profile.Reference, "Company", request.UserId);

        if (string.IsNullOrWhiteSpace(profile.RcNumber))
            return ApplicationResult.Failure("An RC number is required to fetch CAC details.");

        // Cost guard: SmartComply bills per lookup. Already-fetched cases are a no-op unless the
        // caller explicitly asked to refresh.
        if (profile.CacFetchedAt.HasValue && !request.ForceRefresh)
            return ApplicationResult.Success();

        var result = await _smartComply.VerifyCacAdvancedAsync(
            profile.RcNumber.Trim(), profile.CompanyName, DeriveCompanyType(profile.RcNumber), ct);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error ?? "CAC lookup failed.");

        var cac = result.Value;

        profile.SetCacCompanyProfile(
            cac.Status, cac.CompanyType, cac.RegistrationDate, cac.NatureOfBusiness,
            cac.ShareCapital, cac.CompanyId, cac.Address, cac.City, cac.State,
            JsonSerializer.Serialize(cac));

        // Track what this response contained so stale CAC-sourced rows can be pruned afterwards.
        var keptIds = new List<Guid>();

        foreach (var d in cac.Directors)
        {
            var fullName = !string.IsNullOrWhiteSpace(d.FullName)
                ? d.FullName!
                : $"{d.FirstName} {d.OtherName} {d.Surname}".Replace("  ", " ").Trim();

            var existing = profile.FindCacDirector(d.Id, fullName);
            if (existing is not null)
            {
                existing.RefreshCacFields(
                    fullName, d.Surname, d.FirstName, d.OtherName, d.Gender, d.DateOfBirth, d.Nationality,
                    d.Occupation, d.Email, d.PhoneNumber, d.Address, d.City, d.State,
                    d.IsChairman ?? false, d.DateOfAppointment, d.AffiliateType, d.Status,
                    d.TypeOfShares, d.NumSharesAlloted, d.IdentityNumber);
                keptIds.Add(existing.Id);
            }
            else
            {
                var director = RhshfDirector.FromCac(
                    profile.Id, d.Id, fullName, d.Surname, d.FirstName, d.OtherName, d.Gender, d.DateOfBirth,
                    d.Nationality, d.Occupation, d.Email, d.PhoneNumber, d.Address, d.City, d.State,
                    d.IsChairman ?? false, d.DateOfAppointment, d.AffiliateType, d.Status,
                    d.TypeOfShares, d.NumSharesAlloted, d.IdentityNumber);
                profile.ImportDirector(director);
                keptIds.Add(director.Id);
            }
        }

        // Drops CAC-sourced directors absent from this response (left the company, or stale test
        // data). Manually-added directors always survive.
        profile.PruneCacDirectorsNotIn(keptIds);

        profile.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }

    private static string DeriveCompanyType(string rcNumber)
    {
        var rc = rcNumber.Trim().ToUpperInvariant();
        if (rc.StartsWith("BN")) return "BN";
        if (rc.StartsWith("IT")) return "IT";
        return "RC";
    }
}

// ── Manual CRUD ────────────────────────────────────────────────────────────

public record AddRhshfDirectorCommand(
    string Reference, string FullName, string? Bvn, decimal? ShareholdingPercent,
    bool IsChairman, string? Email, string? PhoneNumber, Guid UserId,
    string? Nin = null, RhshfMeansOfIdType? MeansOfIdType = null, string? MeansOfIdNumber = null,
    DateTime? MeansOfIdExpiry = null) : IRequest<ApplicationResult>;

public class AddRhshfDirectorHandler : IRequestHandler<AddRhshfDirectorCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public AddRhshfDirectorHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(AddRhshfDirectorCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        // Profiling adds carry no individual user (token-auth) and pass Guid.Empty — those are the
        // FAC declaring, and are protected from staff deletion. A real UserId means a staff addition.
        var declaredByFac = request.UserId == Guid.Empty;
        var result = RhshfDirector.CreateManual(
            profile.Id, request.FullName, request.Bvn, request.ShareholdingPercent,
            request.IsChairman, request.Email, request.PhoneNumber, declaredByFac);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        var identity = RhshfProfilingPeople.ApplyIdentity(result.Value, request.Nin, request.PhoneNumber, request.Email,
            request.MeansOfIdType, request.MeansOfIdNumber, request.MeansOfIdExpiry);
        if (identity.IsFailure)
            return ApplicationResult.Failure(identity.Error);

        // Capped against the case's total, not just 0-100 on this one row: 60% + 50% was accepted
        // before, because a director cannot see its siblings' holdings.
        var addResult = profile.AddDeclaredDirector(result.Value);
        if (addResult.IsFailure)
            return ApplicationResult.Failure(addResult.Error);

        profile.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

/// <summary>Completes the two fields CAC routinely omits. Deliberately narrow — the rest of a
/// CAC-sourced director's data belongs to CAC and is overwritten on refresh.</summary>
public record UpdateRhshfDirectorCommand(
    string Reference, Guid DirectorId, string? Bvn, decimal? ShareholdingPercent, Guid UserId)
    : IRequest<ApplicationResult>;

public class UpdateRhshfDirectorHandler : IRequestHandler<UpdateRhshfDirectorCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public UpdateRhshfDirectorHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(UpdateRhshfDirectorCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var director = profile.Directors.FirstOrDefault(d => d.Id == request.DirectorId);
        if (director is null)
            return ApplicationResult.Failure("Director not found on this case.");

        var bvnResult = director.UpdateBvn(request.Bvn);
        if (bvnResult.IsFailure)
            return ApplicationResult.Failure(bvnResult.Error);

        // Through the aggregate, which excludes this director from the total it checks against —
        // otherwise its own current holding counts against it and lowering 60% to 55% is refused.
        var shareResult = profile.UpdateDirectorShareholding(request.DirectorId, request.ShareholdingPercent);
        if (shareResult.IsFailure)
            return ApplicationResult.Failure(shareResult.Error);

        profile.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

/// <summary>
/// Changes one director's declared shareholding and nothing else.
/// <para>
/// Separate from <see cref="UpdateRhshfDirectorCommand"/> because that one writes the BVN too, and
/// the FAC-facing form cannot round-trip a BVN: the profiling session DTO exposes presence only
/// (<c>HasBvn</c>), never the number. Reusing it from a shareholding-only form would post a null BVN
/// and wipe the one the bureau checks depend on.
/// </para>
/// </summary>
public record UpdateRhshfDirectorShareholdingCommand(
    string Reference, Guid DirectorId, decimal? ShareholdingPercent, Guid UserId)
    : IRequest<ApplicationResult>;

public class UpdateRhshfDirectorShareholdingHandler
    : IRequestHandler<UpdateRhshfDirectorShareholdingCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public UpdateRhshfDirectorShareholdingHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(
        UpdateRhshfDirectorShareholdingCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var result = profile.UpdateDirectorShareholding(request.DirectorId, request.ShareholdingPercent);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        profile.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

public record RemoveRhshfDirectorCommand(string Reference, Guid DirectorId, Guid UserId) : IRequest<ApplicationResult>;

public class RemoveRhshfDirectorHandler : IRequestHandler<RemoveRhshfDirectorCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public RemoveRhshfDirectorHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(RemoveRhshfDirectorCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var result = profile.RemoveDirector(request.DirectorId);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        profile.SetAuditInfo(request.UserId.ToString());
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
