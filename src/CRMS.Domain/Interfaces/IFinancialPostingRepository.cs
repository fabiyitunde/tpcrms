using CRMS.Domain.Enums;
using CRMS.Domain.Aggregates.Posting;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// The posting orchestrator's records (CRMS-LR-013): instructions with their attempts, confirmations and audit,
/// the account mappings, the GL checks and the per-loan posting locks. Nothing here deletes: an instruction is
/// never removed and a confirmed one never changes back.
/// </summary>
public interface IFinancialPostingRepository
{
    /// <summary>An instruction with its attempts, confirmations and audit, tracked.</summary>
    Task<FinancialPostingInstruction?> GetAsync(Guid id, CancellationToken ct = default);
    Task<FinancialPostingInstruction?> GetByReferenceAsync(string reference, CancellationToken ct = default);
    /// <summary>The instruction for one source transaction of one type, if raised already (one effective posting per instruction).</summary>
    Task<FinancialPostingInstruction?> FindBySourceAsync(PostingSourceSystem source, string sourceTransactionId, FinancialTransactionType type,
        CancellationToken ct = default);
    Task<FinancialPostingInstruction?> FindByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default);
    /// <summary>The reversal raised for a core banking transaction, if any (one per transaction).</summary>
    Task<FinancialPostingInstruction?> FindReversalOfAsync(long cbsLoanId, long cbsTransactionId, CancellationToken ct = default);
    Task<IReadOnlyList<FinancialPostingInstruction>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>How many instructions of these types the CRMS raised (not core banking's own, consumed postings) between the two times:
    /// what a pilot's daily posting limit counts (CRMS-LR-020 §11).</summary>
    Task<int> CountRaisedAsync(IReadOnlyCollection<FinancialTransactionType> types, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    /// <summary>How many instructions the CRMS raised between the two times on facilities of one track (a CPF or NAPEIFP adapter
    /// pilot's daily limit, CRMS-LR-020 §11).</summary>
    Task<int> CountRaisedOnTrackAsync(FacilityTrack track, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    /// <summary>The queue: newest first, without children.</summary>
    Task<IReadOnlyList<FinancialPostingInstruction>> GetQueueAsync(IReadOnlyCollection<PostingStatus>? statuses, Guid? facilityId, int take,
        CancellationToken ct = default);
    /// <summary>Instructions the worker still has something to do for: queued, in flight, rejected but still holding its loan's
    /// posting lock (its read-back failed, so it is read back again), or confirmed and not yet reconciled.
    /// One on hold waits for a person (and the nightly GL check, or Read back, looks again); the worker does not re-read it every pass.</summary>
    Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default);
    Task AddAsync(FinancialPostingInstruction instruction, CancellationToken ct = default);

    /// <summary>Saves the unit of work; false when the database refused it (a unique index or a concurrency token lost a race),
    /// and then every unsaved change is forgotten.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);

    Task<PostingFacilityLock> GetOrCreateLockAsync(Guid facilityId, CancellationToken ct = default);

    Task<PostingAccountMapping?> GetMappingAsync(Guid id, CancellationToken ct = default);
    /// <summary>The mapping in force for a type: the programme's own (its specific code, then its canonical code, as
    /// <see cref="CRMS.Domain.Aggregates.Servicing.SwitchProgrammes.LookupChain(string?)"/> orders them), else the all-programmes one.</summary>
    Task<PostingAccountMapping?> GetActiveMappingAsync(FinancialTransactionType type, string? programme, CancellationToken ct = default);
    Task<PostingAccountMapping?> GetActiveMappingExactAsync(FinancialTransactionType type, string programmeKey, CancellationToken ct = default);
    Task<IReadOnlyList<PostingAccountMapping>> GetMappingsAsync(CancellationToken ct = default);
    Task<int> GetLatestMappingVersionAsync(FinancialTransactionType type, string programmeKey, CancellationToken ct = default);
    Task AddMappingAsync(PostingAccountMapping mapping, CancellationToken ct = default);

    Task<GlPostingReconciliation?> GetGlAsync(long cbsLoanId, long cbsTransactionId, GlEntryKind kind, CancellationToken ct = default);
    Task<IReadOnlyList<GlPostingReconciliation>> GetGlForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task AddGlAsync(GlPostingReconciliation gl, CancellationToken ct = default);
}
