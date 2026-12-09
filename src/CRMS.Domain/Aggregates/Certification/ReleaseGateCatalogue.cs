namespace CRMS.Domain.Aggregates.Certification;

/// <summary>The release gates of CRMS-LR-020 (GATE-G1 to GATE-G8 in the register). Persisted by name: never rename a member.</summary>
public enum ReleaseGateCode
{
    G1,
    G2,
    G3,
    G4,
    G5,
    G6,
    G7,
    G8,
}

/// <summary>The BOA stakeholders whose sign-off gate G8 records (CRMS-LR-020 §10). Persisted by name.</summary>
public enum ReleaseSignatoryRole
{
    TechnicalLead,
    CreditRisk,
    InternalControl,
    FinancialControl,
    ProgrammeOwner,
    ReleaseAuthority,
}

/// <summary>One criterion a gate is assessed on: a short key and the issue's own words.</summary>
public sealed record ReleaseGateCriterionDefinition(string Key, string Text);

/// <summary>One gate as the issue defines it.</summary>
public sealed record ReleaseGateDefinition(ReleaseGateCode Code, string Title, string Acceptance, IReadOnlyList<ReleaseGateCriterionDefinition> Criteria);

/// <summary>
/// The gates and their criteria, from CRMSQA#24 §3 to §10. A gate is opened per programme and environment with these
/// criteria; each is assessed Met (with evidence), Not met, or Not applicable (with the reason), and the gate is signed off
/// through the LR-012 approval engine.
/// </summary>
public static class ReleaseGateCatalogue
{
    /// <summary>The programme code of a gate that covers every programme (an environment-wide switch needs it).</summary>
    public const string AllProgrammes = "ALL";

    private static ReleaseGateCriterionDefinition C(string key, string text) => new(key, text);

    public static readonly IReadOnlyList<ReleaseGateDefinition> All =
    [
        new(ReleaseGateCode.G1, "Architecture and requirement traceability",
            "Every release-critical requirement maps to an implemented component and an executable test; no unresolved architecture conflict for the activation scope.",
            [
                C("G1-01", "The actual existing CRMS architecture is confirmed."),
                C("G1-02", "Integration with CRMS issues #1 to #4 is confirmed."),
                C("G1-03", "The authoritative borrower and facility records are identified."),
                C("G1-04", "Core banking and GL ownership is identified: core banking is the ledger, the schedule engine and the GL."),
                C("G1-05", "No competing loan ledger exists."),
                C("G1-06", "No duplicate financial posting service exists."),
                C("G1-07", "The approved product configuration is verified."),
                C("G1-08", "Database migration compatibility is verified."),
                C("G1-09", "API backward compatibility is verified."),
                C("G1-10", "The financial feature switches are off by default."),
                C("G1-11", "Every release-critical requirement maps to a component and an executable test (the traceability register)."),
            ]),
        new(ReleaseGateCode.G2, "Financial calculation certification",
            "Every golden-master calculation matches independently verified values within the currency rounding policy; no unexplained difference.",
            [
                C("G2-01", "Zero-interest loan."), C("G2-02", "Equal instalment."), C("G2-03", "Equal principal."), C("G2-04", "Flat interest."),
                C("G2-05", "Bullet repayment."), C("G2-06", "Balloon repayment."), C("G2-07", "Interest-only repayment."),
                C("G2-08", "Grace-period calculation."), C("G2-09", "Actual/365 interest."), C("G2-10", "Actual/360 interest."),
                C("G2-11", "Leap-year treatment."), C("G2-12", "Irregular agricultural repayment."), C("G2-13", "Rounding adjustment."),
                C("G2-14", "Partial repayment."), C("G2-15", "Prepayment."), C("G2-16", "Reversal."), C("G2-17", "Final settlement."),
                C("G2-INV1", "Sum of scheduled principal repayments equals the authorised scheduled principal."),
                C("G2-INV2", "Confirmed receipt equals allocated amount plus unapplied amount."),
                C("G2-INV3", "Outstanding principal equals confirmed drawn principal less net principal repayments plus authorised principal adjustments."),
                C("G2-GM", "The golden-master workbook is signed by BOA Finance (decision T1)."),
            ]),
        new(ReleaseGateCode.G3, "Real-database concurrency and idempotency",
            "No duplicate booking, repayment, settlement or reversal, no negative commodity quantity or unauthorised negative obligation, no unapproved posting and no inconsistent projection, on real MySQL, with database constraints enforcing the invariants.",
            [
                C("G3-01", "Duplicate facility booking."), C("G3-02", "Concurrent schedule activation."), C("G3-03", "Concurrent repayment allocation."),
                C("G3-04", "Duplicate bank callbacks."), C("G3-05", "Duplicate grain posting."), C("G3-06", "Concurrent cash and grain repayment."),
                C("G3-07", "Concurrent GMP quantity allocation."), C("G3-08", "Duplicate warehouse receipt use."), C("G3-09", "Concurrent maker-checker decisions."),
                C("G3-10", "Concurrent reversals."), C("G3-11", "Duplicate opening-balance activation."), C("G3-12", "Duplicate core banking posting instruction."),
                C("G3-13", "Worker restart."), C("G3-14", "Database transaction rollback."), C("G3-15", "Out-of-order events."),
                C("G3-16", "Event replay."), C("G3-17", "Multi-instance processing."), C("G3-18", "Unknown external posting outcome."),
                C("G3-DB", "Database constraints enforce the critical invariants independently of the screens."),
            ]),
        new(ReleaseGateCode.G4, "Core banking and GL reconciliation",
            "Every financially confirmed test transaction reconciles to the authoritative accounting record; unknown outcomes stay held; no synthetic transaction hides a difference.",
            [
                C("G4-01", "Successful cash repayment."), C("G4-02", "Successful grain repayment."), C("G4-03", "Mixed repayment."),
                C("G4-04", "Partial repayment."), C("G4-05", "Overpayment."), C("G4-06", "Posting rejection."), C("G4-07", "Core banking timeout."),
                C("G4-08", "Delayed GL posting."), C("G4-09", "Missing GL entry."), C("G4-10", "Duplicate posting callback."),
                C("G4-11", "Wrong facility."), C("G4-12", "Wrong amount."), C("G4-13", "Wrong currency."), C("G4-14", "Reversal."),
                C("G4-15", "Historical opening balance."), C("G4-16", "Final loan settlement."),
                C("G4-CHAIN", "The chain programme transaction, CRMS instruction, core banking posting, GL entries, CRMS mirror and borrower view reconciles."),
            ]),
        new(ReleaseGateCode.G5, "Security and maker-checker",
            "No sensitive financial transaction bypasses its approval policy; routine automated collections follow their own approved control policy.",
            [
                C("G5-01", "Internal Control maker."), C("G5-02", "Internal Control checker."), C("G5-03", "Financial Control maker."),
                C("G5-04", "Financial Control checker."), C("G5-05", "Maker self-approval denied."), C("G5-06", "Approval limits enforced."),
                C("G5-07", "Expired delegation refused."), C("G5-08", "Unauthorised financial posting denied."), C("G5-09", "Approval version mismatch refused."),
                C("G5-10", "Evidence modification detected."), C("G5-11", "Reversal without approval refused."), C("G5-12", "Refund without approval refused."),
                C("G5-13", "Cross-borrower access denied."), C("G5-14", "Cross-programme access denied."), C("G5-15", "Administrative bypass attempt denied."),
                C("G5-AUTO", "Automated collections follow their separately approved control policy."),
            ]),
        new(ReleaseGateCode.G6, "End-to-end staging UAT",
            "Scenarios A to J pass on staging with realistic synthetic data; the UAT report records expected and actual results.",
            [
                C("G6-A", "Scenario A: RH-SHF cash repayment."), C("G6-B", "Scenario B: GMP grain repayment."), C("G6-C", "Scenario C: partial GMP settlement (30 MT, 20 to loan, 10 to cash)."),
                C("G6-D", "Scenario D: mixed repayment (N10m due, N7m cash, N6m grain, N3m excess)."), C("G6-E", "Scenario E: historical FAC."),
                C("G6-F", "Scenario F: CPF."), C("G6-G", "Scenario G: NAPEIFP."), C("G6-H", "Scenario H: reversal."), C("G6-I", "Scenario I: failure recovery."),
                C("G6-J", "Scenario J: security denials, audited."), C("G6-UAT", "UAT-001 to UAT-038 executed with results recorded in the evidence register."),
            ]),
        new(ReleaseGateCode.G7, "Operational readiness",
            "Configuration, monitoring, recovery and runbooks are in place for the activation scope.",
            [
                C("G7-01", "Production configuration inventory."), C("G7-02", "Secrets and credential management."), C("G7-03", "Integration endpoint configuration."),
                C("G7-04", "Core banking and GL connectivity."), C("G7-05", "Monitoring dashboards."), C("G7-06", "Error alerts."),
                C("G7-07", "Reconciliation queues."), C("G7-08", "Background worker health."), C("G7-09", "Database backup."),
                C("G7-10", "Migration recovery plan."), C("G7-11", "Feature switch controls."), C("G7-12", "Incident escalation."),
                C("G7-13", "Financial support ownership."), C("G7-14", "Audit retention."), C("G7-15", "Data protection."),
                C("G7-16", "Disaster recovery."), C("G7-17", "Operational runbooks (docs/loan-repayment/runbooks)."),
            ]),
        new(ReleaseGateCode.G8, "BOA production approval",
            "Explicit sign-off by BOA's authorised stakeholders; a developer's deployment confirmation is not financial acceptance.",
            [
                C("G8-GATES", "Gates G1 to G7 are signed for this programme and environment."),
                C("G8-P0", "No P0 financial integrity defect is open in the activation scope."),
                C("G8-UAT", "BOA accepts the staging UAT evidence (DOD-17)."),
                C("G8-SCOPE", "The activation scope, pilot limits and reconciliation checkpoints are written in the activation plan."),
                C("G8-RISK", "The residual risks are recorded in the final financial certification."),
            ]),
    ];

    public static ReleaseGateDefinition Of(ReleaseGateCode code) => All.Single(g => g.Code == code);

    /// <summary>The six BOA stakeholders G8 records, in the issue's order.</summary>
    public static readonly IReadOnlyList<ReleaseSignatoryRole> G8Signatories = Enum.GetValues<ReleaseSignatoryRole>();

    public static string Label(ReleaseSignatoryRole role) => role switch
    {
        ReleaseSignatoryRole.TechnicalLead => "Technical Lead (architecture and deployment readiness)",
        ReleaseSignatoryRole.CreditRisk => "Credit Risk (loan product and credit lifecycle)",
        ReleaseSignatoryRole.InternalControl => "Internal Control (financial control compliance)",
        ReleaseSignatoryRole.FinancialControl => "Financial Control (posting and reconciliation certification)",
        ReleaseSignatoryRole.ProgrammeOwner => "Programme Owner (business workflow acceptance)",
        ReleaseSignatoryRole.ReleaseAuthority => "BOA Release Authority (final activation decision)",
        _ => role.ToString(),
    };

    /// <summary>A gate's programme, as stored: "ALL" for every programme, else the canonical switch code.</summary>
    public static string NormaliseProgramme(string? programme)
    {
        if (string.IsNullOrWhiteSpace(programme) || string.Equals(programme.Trim(), AllProgrammes, StringComparison.OrdinalIgnoreCase))
            return AllProgrammes;
        return Servicing.SwitchProgrammes.Canonical(programme)!;
    }
}
