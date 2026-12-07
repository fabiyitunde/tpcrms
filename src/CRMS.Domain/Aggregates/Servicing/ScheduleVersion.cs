using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>One instalment of a schedule as core banking produced it, with the opening and closing principal
/// around it (CRMS-LR-004 SCOPE-4).</summary>
public sealed record ScheduleLineValues(
    int Period,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal OpeningPrincipal,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal PenaltiesDue,
    decimal TotalDue,
    decimal ClosingPrincipal);

/// <summary>
/// What a schedule version is recorded from: core banking's schedule, the terms core banking built it on,
/// and who it belongs to. The borrower, product and programme come from the facility record (BR-002), the
/// principal basis from the loan core banking holds (BR-003), never from the case, the EOP or a supply.
/// </summary>
public sealed record ScheduleCapture(
    Guid FacilityId,
    string FacilityReference,
    FacilityTrack Track,
    string? Programme,
    string? ProductCode,
    Guid? ProductId,
    int? FacilityCbsProductId,
    long CbsLoanId,
    string BorrowerPartyName,
    string? BorrowerPartyId,
    string Currency,
    decimal PrincipalBasis,
    int? TermsProductId,
    string TermsCanonical,
    string TermsJson,
    IReadOnlyList<ScheduleLineValues> Lines,
    DateTime AsOf,
    ScheduleVersionSource Source,
    string Reason,
    string? CorrelationId,
    Guid? AmendmentRequestId = null,
    long? CbsRescheduleRequestId = null);

/// <summary>
/// One version of a booked loan's repayment schedule, copied from core banking (CRMS-LR-004): at booking,
/// and again whenever core banking's schedule changes. Core banking stays the schedule engine; this is the
/// CRMS's record of what core banking produced, which terms it produced it from, and whether the CRMS
/// trusts it.
/// <para>
/// Never edited. The lines, terms, totals and fingerprints are written once; only the status moves
/// (Active to Superseded when a newer version takes over, Held to Active when two people adopt it). The
/// SHA-256 <see cref="Fingerprint"/> over the canonical terms and lines lets anyone check a stored version
/// was not altered and that a replay from its terms reproduces it (AM-030).
/// </para>
/// <para>
/// One active version per facility: <see cref="ActiveFacilityKey"/> holds the facility id only while the
/// version is active, and is unique in the database, so two activations racing each other cannot both land
/// (DB-REQ, AM-021). <see cref="VersionNumber"/> is unique per facility.
/// </para>
/// </summary>
public class ScheduleVersion : AggregateRoot
{
    public const string EngineCoreBanking = "core-banking";

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public FacilityTrack Track { get; private set; }
    public string? Programme { get; private set; }
    public string? ProductCode { get; private set; }
    public Guid? ProductId { get; private set; }
    /// <summary>The core banking product the schedule was calculated under: the calculation policy version.</summary>
    public int? CbsProductId { get; private set; }
    public long CbsLoanId { get; private set; }
    public string BorrowerPartyName { get; private set; } = string.Empty;
    public string? BorrowerPartyId { get; private set; }

    public int VersionNumber { get; private set; }
    public ScheduleVersionStatus Status { get; private set; }
    public ScheduleVersionSource Source { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    /// <summary>When core banking was read: the as-of time of every figure in the version.</summary>
    public DateTime AsOf { get; private set; }
    public string? CorrelationId { get; private set; }

    public string Currency { get; private set; } = "NGN";
    /// <summary>The principal core banking scheduled (the loan's principal), which the lines must repay.</summary>
    public decimal PrincipalBasis { get; private set; }
    public decimal TotalPrincipal { get; private set; }
    public decimal TotalInterest { get; private set; }
    public decimal TotalFees { get; private set; }
    public decimal TotalPenalties { get; private set; }
    public decimal TotalDue { get; private set; }
    public int InstalmentCount { get; private set; }
    public DateOnly? FirstDueDate { get; private set; }
    public DateOnly? MaturityDate { get; private set; }

    public string EngineVersion { get; private set; } = EngineCoreBanking;
    public string TermsJson { get; private set; } = "{}";
    /// <summary>SHA-256 of the canonical terms and lines: the version's identity and tamper check.</summary>
    public string Fingerprint { get; private set; } = string.Empty;
    /// <summary>SHA-256 of the lines alone (dates and amounts due), so a payment is never a new version but a
    /// changed date or amount is.</summary>
    public string LinesFingerprint { get; private set; } = string.Empty;

    public bool InvariantsPassed { get; private set; }
    public string? InvariantFailures { get; private set; }
    public string? HeldReason { get; private set; }

    public Guid? SupersedesVersionId { get; private set; }
    public Guid? SupersededByVersionId { get; private set; }
    public DateTime? SupersededAt { get; private set; }
    public DateTime? ActivatedAt { get; private set; }
    public Guid? AmendmentRequestId { get; private set; }
    public long? CbsRescheduleRequestId { get; private set; }

    /// <summary>The facility id while this version is active, null otherwise: unique, so a facility has at most
    /// one active version whatever two writers try at once.</summary>
    public Guid? ActiveFacilityKey { get; private set; }

    /// <summary>Concurrency token, raised on every status change.</summary>
    public int RowVersion { get; private set; }

    private readonly List<ScheduleVersionLine> _lines = [];
    public IReadOnlyList<ScheduleVersionLine> Lines => _lines.AsReadOnly();

    private ScheduleVersion() { }

    /// <summary>
    /// Records core banking's schedule as a new version. <paramref name="holdReason"/> null makes it the active
    /// version (the caller supersedes the previous one); otherwise it is recorded as held with that reason.
    /// Recording never approves, books, posts or instructs anything (BR-010).
    /// </summary>
    public static Result<ScheduleVersion> Record(ScheduleCapture c, int versionNumber, Guid? supersedes, string? holdReason, DateTime now)
    {
        if (c.FacilityId == Guid.Empty)
            return Result.Failure<ScheduleVersion>("A schedule version needs its facility.");
        if (versionNumber < 1)
            return Result.Failure<ScheduleVersion>("Schedule versions are numbered from 1.");
        if (c.Lines.Count == 0)
            return Result.Failure<ScheduleVersion>("Core banking returned no instalments; there is no schedule to record.");
        if (string.IsNullOrWhiteSpace(c.Reason))
            return Result.Failure<ScheduleVersion>("A schedule version needs the reason it was recorded.");

        var failures = ScheduleInvariants.Check(c.Lines, c.PrincipalBasis);
        var hold = holdReason;
        if (failures.Count > 0 && hold is null)
            hold = "The schedule fails the CRMS's checks: " + string.Join(" ", failures);

        var lines = c.Lines.OrderBy(l => l.Period).ToList();
        var v = new ScheduleVersion
        {
            FacilityId = c.FacilityId,
            FacilityReference = c.FacilityReference,
            Track = c.Track,
            Programme = c.Programme,
            ProductCode = c.ProductCode,
            ProductId = c.ProductId,
            CbsProductId = c.TermsProductId ?? c.FacilityCbsProductId,
            CbsLoanId = c.CbsLoanId,
            BorrowerPartyName = c.BorrowerPartyName,
            BorrowerPartyId = c.BorrowerPartyId,
            VersionNumber = versionNumber,
            Source = c.Source,
            Reason = c.Reason.Trim(),
            AsOf = c.AsOf,
            CreatedAt = now,
            CorrelationId = c.CorrelationId,
            Currency = c.Currency,
            PrincipalBasis = c.PrincipalBasis,
            TotalPrincipal = lines.Sum(l => l.PrincipalDue),
            TotalInterest = lines.Sum(l => l.InterestDue),
            TotalFees = lines.Sum(l => l.FeesDue),
            TotalPenalties = lines.Sum(l => l.PenaltiesDue),
            TotalDue = lines.Sum(l => l.TotalDue),
            InstalmentCount = lines.Count,
            FirstDueDate = lines[0].DueDate,
            MaturityDate = lines[^1].DueDate,
            EngineVersion = c.TermsProductId is { } pid ? $"{EngineCoreBanking}:product-{pid}" : EngineCoreBanking,
            TermsJson = c.TermsJson,
            LinesFingerprint = ScheduleFingerprint.OfLines(lines),
            Fingerprint = ScheduleFingerprint.Of(c.TermsCanonical, lines),
            InvariantsPassed = failures.Count == 0,
            InvariantFailures = failures.Count == 0 ? null : string.Join(" ", failures),
            HeldReason = hold,
            Status = hold is null ? ScheduleVersionStatus.Active : ScheduleVersionStatus.Held,
            SupersedesVersionId = hold is null ? supersedes : null,
            ActivatedAt = hold is null ? now : null,
            ActiveFacilityKey = hold is null ? c.FacilityId : null,
            AmendmentRequestId = c.AmendmentRequestId,
            CbsRescheduleRequestId = c.CbsRescheduleRequestId,
            RowVersion = 1,
        };
        foreach (var l in lines)
            v._lines.Add(new ScheduleVersionLine(v.Id, l));
        if (v.Status == ScheduleVersionStatus.Active)
            v.AddDomainEvent(new ScheduleVersionActivatedEvent(v.Id, v.FacilityId, v.VersionNumber, supersedes));
        return Result.Success(v);
    }

    /// <summary>A newer version took over. History only from now on; nothing else about it changes.</summary>
    public Result Supersede(Guid byVersionId, DateTime at)
    {
        if (Status != ScheduleVersionStatus.Active)
            return Result.Failure("Only the active schedule version can be superseded.");
        Status = ScheduleVersionStatus.Superseded;
        SupersededByVersionId = byVersionId;
        SupersededAt = at;
        ActiveFacilityKey = null;
        RowVersion++;
        return Result.Success();
    }

    /// <summary>
    /// Two people adopted this held version (an approved <see cref="ScheduleAmendmentKind.AdoptCoreBankingSchedule"/>
    /// amendment). It must still pass the invariants: a schedule that does not add up is never made active.
    /// </summary>
    public Result Adopt(Guid amendmentRequestId, Guid? supersedes, DateTime at)
    {
        if (Status != ScheduleVersionStatus.Held)
            return Result.Failure("Only a held schedule version can be adopted.");
        if (!InvariantsPassed)
            return Result.Failure("This schedule fails the CRMS's checks and cannot be made active: " + InvariantFailures);
        Status = ScheduleVersionStatus.Active;
        ActivatedAt = at;
        ActiveFacilityKey = FacilityId;
        SupersedesVersionId = supersedes;
        AmendmentRequestId ??= amendmentRequestId;
        Source = ScheduleVersionSource.Adoption;
        RowVersion++;
        AddDomainEvent(new ScheduleVersionActivatedEvent(Id, FacilityId, VersionNumber, supersedes));
        return Result.Success();
    }

    /// <summary>Recomputes the fingerprint from what is stored: false when a stored line or the terms were changed.</summary>
    public bool FingerprintHolds(string termsCanonical) =>
        string.Equals(ScheduleFingerprint.Of(termsCanonical, _lines.OrderBy(l => l.Period).Select(l => l.Values).ToList()), Fingerprint,
            StringComparison.Ordinal);
}

/// <summary>One instalment line of a schedule version. Written with the version, never changed.</summary>
public class ScheduleVersionLine : Entity
{
    public Guid ScheduleVersionId { get; private set; }
    public int Period { get; private set; }
    public DateOnly FromDate { get; private set; }
    public DateOnly DueDate { get; private set; }
    public decimal OpeningPrincipal { get; private set; }
    public decimal PrincipalDue { get; private set; }
    public decimal InterestDue { get; private set; }
    public decimal FeesDue { get; private set; }
    public decimal PenaltiesDue { get; private set; }
    public decimal TotalDue { get; private set; }
    public decimal ClosingPrincipal { get; private set; }

    private ScheduleVersionLine() { }

    internal ScheduleVersionLine(Guid versionId, ScheduleLineValues v)
    {
        ScheduleVersionId = versionId;
        Period = v.Period;
        FromDate = v.FromDate;
        DueDate = v.DueDate;
        OpeningPrincipal = v.OpeningPrincipal;
        PrincipalDue = v.PrincipalDue;
        InterestDue = v.InterestDue;
        FeesDue = v.FeesDue;
        PenaltiesDue = v.PenaltiesDue;
        TotalDue = v.TotalDue;
        ClosingPrincipal = v.ClosingPrincipal;
    }

    public ScheduleLineValues Values => new(Period, FromDate, DueDate, OpeningPrincipal, PrincipalDue, InterestDue, FeesDue,
        PenaltiesDue, TotalDue, ClosingPrincipal);
}

/// <summary>Raised when a schedule version becomes the active one (RepaymentScheduleActivated).</summary>
public record ScheduleVersionActivatedEvent(Guid ScheduleVersionId, Guid FacilityId, int VersionNumber, Guid? SupersededVersionId) : DomainEvent;

/// <summary>
/// CRMS-LR-004 section 6.9 on a schedule: INV-1 principal repaid adds up to the principal scheduled; INV-2 the
/// last closing principal is zero (a bullet or balloon carries its residual in the last line, so the same
/// check holds); INV-3 each line's opening less principal due is its closing; INV-4 each total is principal,
/// interest, fees and penalties; INV-5 no line repays negative principal or leaves more owed than it opened
/// with. Exact to the kobo: decimal, no tolerance.
/// </summary>
public static class ScheduleInvariants
{
    public static List<string> Check(IReadOnlyList<ScheduleLineValues> lines, decimal principalBasis)
    {
        var failures = new List<string>();
        if (lines.Count == 0)
            return ["INV-1: the schedule has no lines."];
        var ordered = lines.OrderBy(l => l.Period).ToList();

        var sum = ordered.Sum(l => l.PrincipalDue);
        if (sum != principalBasis)
            failures.Add($"INV-1: principal due adds up to {sum:0.00}, not the {principalBasis:0.00} scheduled.");
        if (ordered[^1].ClosingPrincipal != 0m)
            failures.Add($"INV-2: the last line leaves {ordered[^1].ClosingPrincipal:0.00} principal outstanding.");

        var opening = principalBasis;
        foreach (var l in ordered)
        {
            if (l.OpeningPrincipal != opening)
                failures.Add($"INV-3: line {l.Period} opens at {l.OpeningPrincipal:0.00}, not the {opening:0.00} the line before closed at.");
            if (l.OpeningPrincipal - l.PrincipalDue != l.ClosingPrincipal)
                failures.Add($"INV-3: line {l.Period} opening {l.OpeningPrincipal:0.00} less principal {l.PrincipalDue:0.00} is not its closing {l.ClosingPrincipal:0.00}.");
            if (l.PrincipalDue + l.InterestDue + l.FeesDue + l.PenaltiesDue != l.TotalDue)
                failures.Add($"INV-4: line {l.Period} total {l.TotalDue:0.00} is not its principal, interest and charges.");
            if (l.PrincipalDue < 0 || l.ClosingPrincipal > l.OpeningPrincipal)
                failures.Add($"INV-5: line {l.Period} amortises negatively.");
            if (l.InterestDue < 0 || l.FeesDue < 0 || l.PenaltiesDue < 0)
                failures.Add($"INV-5: line {l.Period} has a negative amount due.");
            opening = l.ClosingPrincipal;
        }
        return failures;
    }
}

/// <summary>SHA-256 over a canonical, culture-free rendering of a schedule: the same schedule gives the same
/// fingerprint on any server, in any locale or time zone (BR-005).</summary>
public static class ScheduleFingerprint
{
    public static string OfLines(IReadOnlyList<ScheduleLineValues> lines) => Hash(CanonicalLines(lines));

    public static string Of(string termsCanonical, IReadOnlyList<ScheduleLineValues> lines) =>
        Hash(termsCanonical + "\n" + CanonicalLines(lines));

    public static string CanonicalLines(IReadOnlyList<ScheduleLineValues> lines) =>
        string.Join("|", lines.OrderBy(l => l.Period).Select(l => string.Join(",",
            l.Period.ToString(CultureInfo.InvariantCulture),
            l.FromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            l.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            M(l.OpeningPrincipal), M(l.PrincipalDue), M(l.InterestDue), M(l.FeesDue), M(l.PenaltiesDue), M(l.TotalDue),
            M(l.ClosingPrincipal))));

    private static string M(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
