using CRMS.Domain.Aggregates.Certification;

namespace CRMS.Domain.Interfaces;

/// <summary>Release certification (CRMS-LR-020): gates, test runs, the evidence register and shadow postings.</summary>
public interface IReleaseCertificationRepository
{
    // Gates
    Task<ReleaseGate?> GetGateAsync(Guid id, CancellationToken ct = default);
    Task<ReleaseGate?> FindGateAsync(ReleaseGateCode code, string programme, string environment, CancellationToken ct = default);
    /// <summary>Every gate (untracked), with criteria and signatories; one environment, or all when null.</summary>
    Task<List<ReleaseGate>> ListGatesAsync(string? environment, CancellationToken ct = default);
    Task<ReleaseGate?> ReadGateAsync(Guid id, CancellationToken ct = default);
    /// <summary>Whether this gate is signed for the programme in the environment (untracked read).</summary>
    Task<bool> IsSignedAsync(ReleaseGateCode code, string programme, string environment, CancellationToken ct = default);
    Task AddGateAsync(ReleaseGate gate, CancellationToken ct = default);

    // Test runs and the evidence register
    Task<ReleaseTestRun?> GetRunAsync(Guid id, CancellationToken ct = default);
    Task<ReleaseTestRun?> FindRunByFingerprintAsync(string sha256, CancellationToken ct = default);
    Task<List<ReleaseTestRun>> ListRunsAsync(int take, CancellationToken ct = default);
    Task AddRunAsync(ReleaseTestRun run, CancellationToken ct = default);
    Task AddEvidenceAsync(IEnumerable<ReleaseEvidenceRecord> records, CancellationToken ct = default);
    Task<ReleaseEvidenceRecord?> GetEvidenceAsync(Guid id, CancellationToken ct = default);
    /// <summary>A run's evidence lines, tracked (for review).</summary>
    Task<List<ReleaseEvidenceRecord>> GetRunEvidenceAsync(Guid runId, CancellationToken ct = default);
    /// <summary>Evidence lines (untracked), newest first, filtered by issue, requirement or test text.</summary>
    Task<List<ReleaseEvidenceRecord>> SearchEvidenceAsync(string? issue, string? requirement, string? text, int take, CancellationToken ct = default);

    // Shadow postings
    Task<ShadowPostingRecord?> FindShadowAsync(string sourceSystem, string sourceTransactionId, string transactionType, CancellationToken ct = default);
    Task AddShadowAsync(ShadowPostingRecord record, CancellationToken ct = default);

    // Pilot daily limits (CRMS-LR-020 §11)
    Task<int> CountSlotsAsync(string switchName, DateOnly day, CancellationToken ct = default);
    Task<bool> HoldsSlotAsync(string switchName, DateOnly day, string sourceKey, CancellationToken ct = default);
    /// <summary>Saves the claim on its own; false when the number (or this posting's slot) was taken a moment ago.</summary>
    Task<bool> TryClaimSlotAsync(PilotDailySlot slot, CancellationToken ct = default);
    /// <summary>Shadow records still to compare, tracked, oldest first.</summary>
    Task<List<ShadowPostingRecord>> GetPendingShadowAsync(int take, CancellationToken ct = default);
    Task<List<ShadowPostingRecord>> ListShadowAsync(int take, CancellationToken ct = default);
    /// <summary>The core banking transactions already matched to a shadow record on this loan: one transaction matches one record.</summary>
    Task<List<long>> GetMatchedShadowTransactionsAsync(long cbsLoanId, CancellationToken ct = default);

    /// <summary>Saves; false with nothing written when another save changed the same row (its revision) or took the same
    /// unique key first.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
