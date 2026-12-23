using CRMS.Application.Common;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;

namespace CRMS.Application.Rhshf.Commands;

// Admin > RH-SHF Appraisal Thresholds: the financial appraisal's acceptance criteria and the two
// rates its model depends on. Each appraisal snapshots the values it was measured against, so a
// change here never alters a saved report.

public record GetRhshfAppraisalThresholdsQuery : IRequest<ApplicationResult<RhshfAppraisalThresholdsAdminDto>>;

public record RhshfAppraisalThresholdsAdminDto(
    RhshfAppraisalThresholdsDto Values, DateTime? ModifiedAt, string? ModifiedBy);

public class GetRhshfAppraisalThresholdsHandler
    : IRequestHandler<GetRhshfAppraisalThresholdsQuery, ApplicationResult<RhshfAppraisalThresholdsAdminDto>>
{
    private readonly IRhshfAppraisalThresholdsRepository _repo;

    public GetRhshfAppraisalThresholdsHandler(IRhshfAppraisalThresholdsRepository repo) => _repo = repo;

    public async Task<ApplicationResult<RhshfAppraisalThresholdsAdminDto>> Handle(
        GetRhshfAppraisalThresholdsQuery request, CancellationToken ct = default)
    {
        var t = await _repo.GetActiveAsync(ct);
        return t is null
            ? ApplicationResult<RhshfAppraisalThresholdsAdminDto>.Failure("No active appraisal thresholds are configured.")
            : ApplicationResult<RhshfAppraisalThresholdsAdminDto>.Success(
                new RhshfAppraisalThresholdsAdminDto(RhshfAppraisalThresholdsDto.From(t), t.ModifiedAt, t.ModifiedBy));
    }
}

public record UpdateRhshfAppraisalThresholdsCommand(
    decimal MinDscr, decimal HurdleRatePercent, decimal MinBorrowerEquityPercent,
    decimal MaxLoanToPeakTurnoverPercent, decimal ObligorLimit, decimal MinBcr, decimal BankChargesPercent,
    decimal MinGrossMarginPercent, decimal MinYieldHeadroomPercent, decimal MinPriceHeadroomPercent,
    Guid UserId, string UserName,
    // Audited accounts pass marks; null leaves them as they are.
    decimal? MinCurrentRatio = null, decimal? MinQuickRatio = null,
    decimal? MinNetMarginPercent = null, decimal? MaxGearing = null,
    // The credit paper's Minister line; null leaves it as it is.
    decimal? MinisterApprovalThreshold = null) : IRequest<ApplicationResult>;

public class UpdateRhshfAppraisalThresholdsHandler : IRequestHandler<UpdateRhshfAppraisalThresholdsCommand, ApplicationResult>
{
    private readonly IRhshfAppraisalThresholdsRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly AuditService? _audit;

    public UpdateRhshfAppraisalThresholdsHandler(IRhshfAppraisalThresholdsRepository repo, IRoleRepository roles,
        IUnitOfWork uow, AuditService? audit = null)
    {
        _repo = repo;
        _roles = roles;
        _uow = uow;
        _audit = audit;
    }

    public async Task<ApplicationResult> Handle(UpdateRhshfAppraisalThresholdsCommand request, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name);
        if (!roles.Contains(Roles.SystemAdmin))
            return ApplicationResult.Failure("Only a system administrator can change the appraisal thresholds.");

        var t = await _repo.GetActiveAsync(ct);
        if (t is null)
            return ApplicationResult.Failure("No active appraisal thresholds are configured.");

        var before = RhshfAppraisalThresholdsDto.From(t);
        var result = t.Update(
            request.MinDscr, request.HurdleRatePercent, request.MinBorrowerEquityPercent,
            request.MaxLoanToPeakTurnoverPercent, request.ObligorLimit, request.MinBcr, request.BankChargesPercent,
            request.MinGrossMarginPercent, request.MinYieldHeadroomPercent, request.MinPriceHeadroomPercent);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (request.MinCurrentRatio is not null || request.MinQuickRatio is not null
            || request.MinNetMarginPercent is not null || request.MaxGearing is not null)
        {
            var marks = t.AccountsPassMarks;
            var set = t.SetAccountsPassMarks(
                request.MinCurrentRatio ?? marks.MinCurrentRatio, request.MinQuickRatio ?? marks.MinQuickRatio,
                request.MinNetMarginPercent ?? marks.MinNetMarginPercent, request.MaxGearing ?? marks.MaxGearing);
            if (set.IsFailure)
                return ApplicationResult.Failure(set.Error);
        }

        if (request.MinisterApprovalThreshold is { } minister && t.SetMinisterApprovalThreshold(minister) is { IsFailure: true } ministerSet)
            return ApplicationResult.Failure(ministerSet.Error);

        t.SetAuditInfo(request.UserName);
        _repo.Update(t);
        await _uow.SaveChangesAsync(ct);

        if (_audit is not null)
            await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
                "RH-SHF appraisal thresholds changed.",
                nameof(RhshfAppraisalThresholds), t.Id, "RH-SHF appraisal thresholds", request.UserId, request.UserName,
                Roles.SystemAdmin, oldValues: before, newValues: RhshfAppraisalThresholdsDto.From(t), ct: ct);
        return ApplicationResult.Success();
    }
}
