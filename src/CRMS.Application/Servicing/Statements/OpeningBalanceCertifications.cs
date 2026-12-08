namespace CRMS.Application.Servicing.Statements;

/// <summary>Where a historical facility's opening balance stands with CRMS-LR-015 certification.</summary>
public enum OpeningBalanceCertificationState
{
    /// <summary>Being reconstructed or awaiting IC/FC certification: no figure may be shown as authoritative.</summary>
    UnderCertification,
    /// <summary>Certified by IC and FC on a fingerprinted snapshot.</summary>
    Certified,
}

/// <summary>
/// A historical facility's opening balance as CRMS-LR-015 (CRMSQA#19) certified it, or is certifying it. The figures
/// are only given when <see cref="State"/> is Certified; while under certification they are null and nothing may
/// print them (FAC-009, FAC-016).
/// </summary>
/// <param name="OpeningDate">The day the opening balance is struck at (the cut-over).</param>
public sealed record OpeningBalanceCertificationView(
    OpeningBalanceCertificationState State,
    DateOnly OpeningDate,
    decimal? Principal,
    decimal? Interest,
    decimal? Fees,
    decimal? Penalties,
    DateTime? CertifiedAt,
    string? Reference);

/// <summary>
/// The LR-016 side of the LR-015 contract: the statement feed only reads a facility's certification state, it never
/// builds or changes one. Null means the facility is not a historical onboarding (its whole history is in the mirror).
/// The LR-015 work registers its own implementation in place of <see cref="NoOpeningBalanceCertifications"/>.
/// </summary>
public interface IOpeningBalanceCertifications
{
    Task<OpeningBalanceCertificationView?> GetAsync(Guid facilityId, CancellationToken ct = default);
}

/// <summary>Until historical onboarding (CRMS-LR-015) is in, no facility has a certification.</summary>
public sealed class NoOpeningBalanceCertifications : IOpeningBalanceCertifications
{
    public Task<OpeningBalanceCertificationView?> GetAsync(Guid facilityId, CancellationToken ct = default) =>
        Task.FromResult<OpeningBalanceCertificationView?>(null);
}
