using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;

namespace CRMS.Application.Servicing;

// Closing a reconciliation exception by hand (CRMS-LR-006 L6-EXC, LR-005 SL-R09): one person records
// what was found and done, a different person confirms or rejects it. Only the exception changes:
// nothing here writes a balance, and nothing is posted to core banking. Roles come from the database,
// never from what the page says the user is.

/// <summary>The first person proposes a resolution, with a note saying what was found and done.</summary>
public record RequestServicingExceptionResolveCommand(Guid ExceptionId, string Note, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

/// <summary>A second person confirms the proposed resolution; the exception is Resolved.</summary>
public record ConfirmServicingExceptionResolveCommand(Guid ExceptionId, string? Note, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

/// <summary>A second person turns the proposal down; the exception stays open.</summary>
public record RejectServicingExceptionResolveCommand(Guid ExceptionId, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

/// <summary>The shared work of the three steps: load, check the person's roles, apply, save.</summary>
public abstract class ServicingExceptionResolutionHandlerBase
{
    private readonly ILoanServicingRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly AuditService? _audit;

    protected ServicingExceptionResolutionHandlerBase(ILoanServicingRepository repo, IRoleRepository roles, AuditService? audit)
    {
        _repo = repo;
        _roles = roles;
        _audit = audit;
    }

    protected async Task<ApplicationResult> ApplyAsync(
        Guid exceptionId, Guid userId, string userName, string what,
        Func<ServicingReconciliationException, IReadOnlyList<string>, DateTime, Result> step, string? note, CancellationToken ct)
    {
        var x = await _repo.GetExceptionForResolutionAsync(exceptionId, ct);
        if (x is null)
            return ApplicationResult.Failure("That difference was not found.");

        var roles = (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();
        var result = step(x, roles, DateTime.UtcNow);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (!await _repo.TrySaveExceptionAsync(ct))
            return ApplicationResult.Failure("Someone else, or the reconciliation, changed this difference at the same moment. Reload and check it again.");

        if (_audit is not null)
            await _audit.LogAsync(AuditAction.Update, AuditCategory.Integration,
                $"{what} the resolution of reconciliation difference {x.ExceptionType} on facility {x.FacilityReference}.",
                nameof(ServicingReconciliationException), x.Id, x.FacilityReference, userId, userName, string.Join(",", roles),
                newValues: new { x.Status, Note = note, x.Expected, x.Actual }, ct: ct);
        return ApplicationResult.Success();
    }
}

public class RequestServicingExceptionResolveHandler
    : ServicingExceptionResolutionHandlerBase, IRequestHandler<RequestServicingExceptionResolveCommand, ApplicationResult>
{
    public RequestServicingExceptionResolveHandler(ILoanServicingRepository repo, IRoleRepository roles, AuditService? audit = null)
        : base(repo, roles, audit) { }

    public Task<ApplicationResult> Handle(RequestServicingExceptionResolveCommand request, CancellationToken ct = default) =>
        ApplyAsync(request.ExceptionId, request.UserId, request.UserName, "Proposed",
            (x, roles, at) => x.RequestResolve(request.UserId, request.UserName, roles, request.Note, at), request.Note, ct);
}

public class ConfirmServicingExceptionResolveHandler
    : ServicingExceptionResolutionHandlerBase, IRequestHandler<ConfirmServicingExceptionResolveCommand, ApplicationResult>
{
    public ConfirmServicingExceptionResolveHandler(ILoanServicingRepository repo, IRoleRepository roles, AuditService? audit = null)
        : base(repo, roles, audit) { }

    public Task<ApplicationResult> Handle(ConfirmServicingExceptionResolveCommand request, CancellationToken ct = default) =>
        ApplyAsync(request.ExceptionId, request.UserId, request.UserName, "Confirmed",
            (x, roles, at) => x.ConfirmResolve(request.UserId, request.UserName, roles, request.Note, at), request.Note, ct);
}

public class RejectServicingExceptionResolveHandler
    : ServicingExceptionResolutionHandlerBase, IRequestHandler<RejectServicingExceptionResolveCommand, ApplicationResult>
{
    public RejectServicingExceptionResolveHandler(ILoanServicingRepository repo, IRoleRepository roles, AuditService? audit = null)
        : base(repo, roles, audit) { }

    public Task<ApplicationResult> Handle(RejectServicingExceptionResolveCommand request, CancellationToken ct = default) =>
        ApplyAsync(request.ExceptionId, request.UserId, request.UserName, "Rejected",
            (x, roles, at) => x.RejectResolve(request.UserId, request.UserName, roles, request.Reason, at), request.Reason, ct);
}
