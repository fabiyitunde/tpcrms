using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>What the exception register list is filtered by (CRMS-LR-014 staff screens and API).</summary>
public sealed record FinancialExceptionFilter(
    IReadOnlyCollection<ServicingExceptionStatus>? Statuses = null,
    IReadOnlyCollection<FinancialExceptionStage>? Stages = null,
    IReadOnlyCollection<ServicingExceptionType>? Types = null,
    IReadOnlyCollection<ServicingExceptionSeverity>? Severities = null,
    Guid? FacilityId = null,
    Guid? AssignedToUserId = null,
    string? Search = null,
    int Take = 200);

/// <summary>
/// Correction requests (CRMS-LR-014) and the exception register's own reads. Every write goes through <see cref="TrySaveAsync"/>,
/// which answers false when the database refused it (a unique slot or a concurrency token lost a race), so the loser writes nothing.
/// </summary>
public interface IFinancialCorrectionRepository
{
    /// <summary>A correction with its audit, tracked.</summary>
    Task<FinancialCorrectionRequest?> GetAsync(Guid id, CancellationToken ct = default);
    Task<FinancialCorrectionRequest?> GetByReferenceAsync(string reference, CancellationToken ct = default);
    Task<FinancialCorrectionRequest?> FindByKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<FinancialCorrectionRequest?> FindByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default);
    Task<FinancialCorrectionRequest?> FindByPostingAsync(Guid instructionId, CancellationToken ct = default);
    /// <summary>Every correction of one original core banking transaction (all its revisions), oldest first, without children.</summary>
    Task<IReadOnlyList<FinancialCorrectionRequest>> GetForOriginalAsync(long cbsLoanId, long rootTransactionId, CancellationToken ct = default);
    /// <summary>Every correction naming this CRMS instruction (a cancellation of it, or a reversal of it), without children.</summary>
    Task<IReadOnlyList<FinancialCorrectionRequest>> GetForInstructionAsync(Guid instructionId, CancellationToken ct = default);
    Task<IReadOnlyList<FinancialCorrectionRequest>> GetForApprovalTargetAsync(Guid approvalRequestId, CancellationToken ct = default);
    Task<IReadOnlyList<FinancialCorrectionRequest>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>The list, newest first, without children.</summary>
    Task<IReadOnlyList<FinancialCorrectionRequest>> ListAsync(IReadOnlyCollection<CorrectionStatus>? statuses, Guid? facilityId, int take,
        CancellationToken ct = default);
    /// <summary>The corrections the worker still has something to do for: waiting for their approval, approved, on hold, with core
    /// banking or waiting for reconciliation.</summary>
    Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default);
    Task AddAsync(FinancialCorrectionRequest correction, CancellationToken ct = default);

    /// <summary>The register, filtered, most severe and oldest first, without children.</summary>
    Task<IReadOnlyList<ServicingReconciliationException>> QueryExceptionsAsync(FinancialExceptionFilter filter, CancellationToken ct = default);
    /// <summary>One exception with its resolution steps and evidence, tracked.</summary>
    Task<ServicingReconciliationException?> GetExceptionAsync(Guid id, CancellationToken ct = default);
    Task<ServicingReconciliationException?> GetExceptionByReferenceAsync(string reference, CancellationToken ct = default);
    Task<FinancialExceptionEvidence?> GetEvidenceAsync(Guid evidenceId, CancellationToken ct = default);

    Task<bool> TrySaveAsync(CancellationToken ct = default);
    /// <summary>Forgets everything tracked, after a lost race.</summary>
    void Clear();
}
