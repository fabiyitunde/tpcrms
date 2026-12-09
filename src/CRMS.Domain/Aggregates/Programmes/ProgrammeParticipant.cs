using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>What the programme source says about one participant, as it sent it.</summary>
public sealed record ProgrammeParticipantDetails(
    string ProgrammeCode,
    ProgrammeParticipantType ParticipantType,
    string SourceSystem,
    string SourceParticipantId,
    int SourceVersion,
    string Name,
    string? RegistrationNumber,
    string? RegistrationAuthority,
    string? State,
    string? Lga,
    string? BoaAccountNumber,
    string? CallbackUrl,
    string? SourceReference,
    ProgrammeEligibilityStatus Eligibility = ProgrammeEligibilityStatus.Pending,
    string? EligibilityReason = null);

/// <summary>
/// One programme participant (CRMS-LR-019 A19-TBL ProgrammeBorrowerMapping, CPF-001, CPF-002): a cooperative mapped to its
/// authoritative registration record, or one of its members with the eligibility the programme source recorded. Keyed on the source's
/// own id, never on a name (A19-CANON): the database holds one row per (programme, participant type, source id), and one cooperative per
/// normalised registration number.
/// <para>
/// A participant is never a borrower by being one (A19-NOLOAN, ADP-002): it owes nothing and has no facility until a credit decision
/// approved a facility mapping naming it as the legal borrower. Its core banking client is resolved from its BOA account by a verification
/// one person records and a different person confirms.
/// </para>
/// </summary>
public class ProgrammeParticipant : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public ProgrammeParticipantType ParticipantType { get; private set; }
    public string SourceSystem { get; private set; } = string.Empty;
    public string SourceParticipantId { get; private set; } = string.Empty;
    public int SourceVersion { get; private set; }
    /// <summary>A member's cooperative. Null for a cooperative.</summary>
    public Guid? ParentParticipantId { get; private set; }
    /// <summary>Display only; never a key.</summary>
    public string Name { get; private set; } = string.Empty;
    /// <summary>The registration number, normalised (upper case, letters and digits only). Unique per programme and type.</summary>
    public string? RegistrationNumber { get; private set; }
    public string? RegistrationAuthority { get; private set; }
    public string? State { get; private set; }
    public string? Lga { get; private set; }
    /// <summary>The BOA account the participant would repay from, when it borrows. Full for staff; never sent out.</summary>
    public string? BoaAccountNumber { get; private set; }
    public long? CbsClientId { get; private set; }
    /// <summary>Where the programme source wants this participant's updates (a cooperative's portal callback).</summary>
    public string? CallbackUrl { get; private set; }
    public string? SourceReference { get; private set; }
    public string ContentHash { get; private set; } = string.Empty;

    public ProgrammeVerificationStatus VerificationStatus { get; private set; }
    public Guid? VerificationRecordedByUserId { get; private set; }
    public string? VerificationRecordedBy { get; private set; }
    public DateTime? VerificationRecordedAt { get; private set; }
    public string? VerificationNote { get; private set; }
    public Guid? VerifiedByUserId { get; private set; }
    public string? VerifiedBy { get; private set; }
    public DateTime? VerifiedAt { get; private set; }

    public ProgrammeEligibilityStatus Eligibility { get; private set; }
    public string? EligibilityReason { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    /// <summary>Concurrency token, raised on every change.</summary>
    public int Version { get; private set; }

    private ProgrammeParticipant() { }

    public bool IsVerified => VerificationStatus == ProgrammeVerificationStatus.Verified;

    public static string? NormaliseRegistration(string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return null;
        var compact = new string(number.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return compact.Length == 0 ? null : compact;
    }

    /// <summary>The fingerprint of what the source sent, so a resend of the same version is told apart from a changed one.</summary>
    public static string Fingerprint(ProgrammeParticipantDetails d, string? parentSourceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",
            d.ProgrammeCode, d.ParticipantType, d.SourceParticipantId, d.SourceVersion, d.Name.Trim(), NormaliseRegistration(d.RegistrationNumber),
            d.RegistrationAuthority?.Trim(), d.State?.Trim(), d.Lga?.Trim(), d.BoaAccountNumber?.Trim(), d.CallbackUrl?.Trim(), d.SourceReference?.Trim(),
            d.Eligibility, d.EligibilityReason?.Trim(), parentSourceId)))).ToLowerInvariant();

    public static Result<ProgrammeParticipant> Register(ProgrammeParticipantDetails d, ProgrammeParticipant? parent, DateTime nowUtc)
    {
        var check = Check(d, parent);
        if (check.IsFailure)
            return Result.Failure<ProgrammeParticipant>(check.Error);
        var p = new ProgrammeParticipant
        {
            ProgrammeCode = SwitchProgrammes.Canonical(d.ProgrammeCode)!,
            ParticipantType = d.ParticipantType,
            SourceSystem = d.SourceSystem.Trim(),
            SourceParticipantId = d.SourceParticipantId.Trim(),
            ParentParticipantId = parent?.Id,
            VerificationStatus = ProgrammeVerificationStatus.Unverified,
            Version = 1,
        };
        p.Apply(d, parent, nowUtc);
        p.SetAuditInfo(d.SourceSystem, isNew: true);
        return Result.Success(p);
    }

    private static Result Check(ProgrammeParticipantDetails d, ProgrammeParticipant? parent)
    {
        if (SwitchProgrammes.Canonical(d.ProgrammeCode) is null)
            return Result.Failure("The programme is required.");
        if (string.IsNullOrWhiteSpace(d.SourceParticipantId) || d.SourceParticipantId.Trim().Length > 100)
            return Result.Failure("The participant's id is required (up to 100 characters).");
        if (d.SourceVersion < 1)
            return Result.Failure("The participant's version starts at 1.");
        if (string.IsNullOrWhiteSpace(d.Name))
            return Result.Failure("The participant's name is required.");
        if (d.ParticipantType == ProgrammeParticipantType.Cooperative && NormaliseRegistration(d.RegistrationNumber) is null)
            return Result.Failure("A cooperative is mapped to its registration record: its registration number is required.");
        // NAP-001: an ESP is mapped to its authoritative accreditation record, by its accreditation number.
        if (d.ParticipantType == ProgrammeParticipantType.Esp && NormaliseRegistration(d.RegistrationNumber) is null)
            return Result.Failure("An ESP is mapped to its accreditation record: its accreditation number is required.");
        if (d.ParticipantType == ProgrammeParticipantType.Farmer && parent is not null && parent.ParticipantType != ProgrammeParticipantType.Esp)
            return Result.Failure("A farmer beneficiary is recorded under its ESP.");
        if (d.ParticipantType == ProgrammeParticipantType.CooperativeMember && parent is not null && parent.ParticipantType != ProgrammeParticipantType.Cooperative)
            return Result.Failure("A member is recorded under its cooperative.");
        if (d.ParticipantType is ProgrammeParticipantType.CooperativeMember or ProgrammeParticipantType.Farmer && parent is null)
            return Result.Failure("A member is recorded under its cooperative (or a farmer under its ESP): the parent is not known to the CRMS.");
        if (parent is not null && parent.ProgrammeCode != SwitchProgrammes.Canonical(d.ProgrammeCode))
            return Result.Failure("A participant and its parent must be in the same programme.");
        if (d.CallbackUrl is { Length: > 0 } url && !Uri.TryCreate(url.Trim(), UriKind.Absolute, out _))
            return Result.Failure("The callback URL is not a valid address.");
        return Result.Success();
    }

    private void Apply(ProgrammeParticipantDetails d, ProgrammeParticipant? parent, DateTime nowUtc)
    {
        SourceVersion = d.SourceVersion;
        Name = d.Name.Trim();
        RegistrationNumber = NormaliseRegistration(d.RegistrationNumber);
        RegistrationAuthority = Blank(d.RegistrationAuthority);
        State = Blank(d.State);
        Lga = Blank(d.Lga);
        CallbackUrl = Blank(d.CallbackUrl);
        SourceReference = Blank(d.SourceReference);
        Eligibility = d.Eligibility;
        EligibilityReason = Blank(d.EligibilityReason);
        var account = Blank(d.BoaAccountNumber);
        if (account != BoaAccountNumber)
        {
            // A different account means a different core banking client: the verification is done again.
            BoaAccountNumber = account;
            CbsClientId = null;
            if (VerificationStatus is ProgrammeVerificationStatus.Verified or ProgrammeVerificationStatus.PendingConfirmation)
                VerificationStatus = ProgrammeVerificationStatus.Unverified;
        }
        ContentHash = Fingerprint(d, parent?.SourceParticipantId);
        UpdatedAt = nowUtc;
    }

    /// <summary>
    /// A later version from the source. An older or equal version changes nothing (false); the same version with different content is
    /// refused, since the source must raise the version to change what it sent.
    /// </summary>
    public Result<bool> ApplyUpdate(ProgrammeParticipantDetails d, ProgrammeParticipant? parent, DateTime nowUtc)
    {
        if (d.ParticipantType != ParticipantType)
            return Result.Failure<bool>($"Participant {SourceParticipantId} is recorded as {ParticipantType}; it cannot be sent as {d.ParticipantType}.");
        if (SwitchProgrammes.Canonical(d.ProgrammeCode) != ProgrammeCode)
            return Result.Failure<bool>($"Participant {SourceParticipantId} belongs to programme {ProgrammeCode}.");
        if (parent?.Id != ParentParticipantId)
            return Result.Failure<bool>($"Participant {SourceParticipantId} is recorded under a different cooperative.");
        if (d.SourceVersion < SourceVersion)
            return Result.Success(false);
        var hash = Fingerprint(d, parent?.SourceParticipantId);
        if (d.SourceVersion == SourceVersion)
            return hash == ContentHash
                ? Result.Success(false)
                : Result.Failure<bool>($"Version {d.SourceVersion} of participant {SourceParticipantId} was already received with different content. Send a new version.");
        var check = Check(d, parent);
        if (check.IsFailure)
            return Result.Failure<bool>(check.Error);
        Apply(d, parent, nowUtc);
        Touch();
        return Result.Success(true);
    }

    /// <summary>The first person records the check of the registration record and the core banking client its BOA account resolves to.</summary>
    public Result RecordVerification(long cbsClientId, string note, Guid userId, string userName, DateTime nowUtc)
    {
        if (ParticipantType is ProgrammeParticipantType.Farmer)
            return Result.Failure("A farmer beneficiary is never a BOA borrower and has no core banking client to verify.");
        if (VerificationStatus == ProgrammeVerificationStatus.Verified)
            return Result.Failure("The participant is already verified.");
        if (string.IsNullOrWhiteSpace(BoaAccountNumber))
            return Result.Failure("The participant has no BOA account to resolve its core banking client from.");
        if (cbsClientId <= 0)
            return Result.Failure("The BOA account did not resolve to a core banking client.");
        if (string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say what was checked against the registration record.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again.");
        CbsClientId = cbsClientId;
        VerificationStatus = ProgrammeVerificationStatus.PendingConfirmation;
        VerificationRecordedByUserId = userId;
        VerificationRecordedBy = userName;
        VerificationRecordedAt = nowUtc;
        VerificationNote = note.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>A different person confirms (or rejects) the recorded verification.</summary>
    public Result ConfirmVerification(bool confirm, string? reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (VerificationStatus != ProgrammeVerificationStatus.PendingConfirmation)
            return Result.Failure("There is no recorded verification waiting for confirmation.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again.");
        if (userId == VerificationRecordedByUserId)
            return Result.Failure("You recorded this verification, so a second person must confirm it.");
        if (!confirm && string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the verification.");
        VerificationStatus = confirm ? ProgrammeVerificationStatus.Verified : ProgrammeVerificationStatus.Rejected;
        VerifiedByUserId = userId;
        VerifiedBy = userName;
        VerifiedAt = nowUtc;
        if (!confirm)
        {
            VerificationNote = $"{VerificationNote} Rejected: {reason!.Trim()}";
            CbsClientId = null;
        }
        Touch(nowUtc);
        return Result.Success();
    }

    private void Touch(DateTime? at = null)
    {
        UpdatedAt = at ?? DateTime.UtcNow;
        Version++;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
