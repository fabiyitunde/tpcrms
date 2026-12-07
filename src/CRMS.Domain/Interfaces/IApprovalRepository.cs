using CRMS.Domain.Aggregates.Approvals;

namespace CRMS.Domain.Interfaces;

/// <summary>The approval engine's store (CRMS-LR-012): requests with their versions, decisions,
/// evidence and trail; the versioned matrix; and acting assignments.</summary>
public interface IApprovalRepository
{
    /// <summary>The request with everything appended to it, tracked for change.</summary>
    Task<ApprovalRequest?> GetRequestAsync(Guid id, CancellationToken ct = default);
    /// <summary>The same, untracked, for reading.</summary>
    Task<ApprovalRequest?> ReadRequestAsync(Guid id, CancellationToken ct = default);
    Task<ApprovalRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default);
    /// <summary>Requests waiting at one of these stages, untracked, oldest first.</summary>
    Task<List<ApprovalRequest>> GetAwaitingAsync(IReadOnlyCollection<ApprovalStage> stages, CancellationToken ct = default);
    /// <summary>Requests this person raised or has decided on, newest first, untracked.</summary>
    Task<List<ApprovalRequest>> GetInvolvingAsync(Guid userId, int take, CancellationToken ct = default);
    /// <summary>Approved requests no posting has used yet (CRMS-LR-013).</summary>
    Task<List<ApprovalRequest>> GetApprovedUnexecutedAsync(int take, CancellationToken ct = default);
    Task<ApprovalEvidence?> GetEvidenceAsync(Guid evidenceId, CancellationToken ct = default);
    Task AddRequestAsync(ApprovalRequest request, CancellationToken ct = default);

    Task<ApprovalMatrixVersion?> GetMatrixInForceAsync(DateTime asOf, CancellationToken ct = default);
    Task<ApprovalMatrixVersion?> GetMatrixVersionAsync(Guid id, CancellationToken ct = default);
    Task<ApprovalMatrixVersion?> GetActiveMatrixAsync(CancellationToken ct = default);
    Task<List<ApprovalMatrixVersion>> GetMatrixVersionsAsync(CancellationToken ct = default);
    Task<int> GetMaxMatrixVersionAsync(CancellationToken ct = default);
    Task AddMatrixVersionAsync(ApprovalMatrixVersion version, CancellationToken ct = default);

    Task<ApprovalDelegation?> GetDelegationAsync(Guid id, CancellationToken ct = default);
    /// <summary>Every approved assignment naming this person as the stand-in, untracked.</summary>
    Task<List<ApprovalDelegation>> GetDelegationsForDelegateAsync(Guid delegateUserId, CancellationToken ct = default);
    Task<List<ApprovalDelegation>> GetDelegationsAsync(int take, CancellationToken ct = default);
    Task AddDelegationAsync(ApprovalDelegation delegation, CancellationToken ct = default);

    /// <summary>
    /// Saves. False, with nothing written, when someone else changed the same row first (the revision no
    /// longer matches) or a unique key was taken (the same originating key, the same matrix version).
    /// </summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
