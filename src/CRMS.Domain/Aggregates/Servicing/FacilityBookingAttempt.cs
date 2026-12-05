using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One booking attempt on a facility: who made it, when, what core banking answered and what the
/// exposure check found just before (FR-015, FR-018). Child of CreditFacility, append-only: written
/// once and never changed, so the history shows every retry, resume and failure in order.
/// </summary>
public class FacilityBookingAttempt : Entity
{
    public Guid CreditFacilityId { get; private set; }
    public int AttemptNumber { get; private set; }
    public DateTime AttemptedAt { get; private set; }
    public Guid? AttemptedByUserId { get; private set; }
    /// <summary>Who or what made the attempt when it was not a person, e.g. the startup back-fill.</summary>
    public string? AttemptedBy { get; private set; }
    public FacilityBookingOutcome Outcome { get; private set; }
    public long? CbsLoanId { get; private set; }
    public string? CbsLoanAccountNumber { get; private set; }
    /// <summary>Core banking picked up a loan an earlier attempt had created, rather than creating one.</summary>
    public bool Resumed { get; private set; }
    public string? ErrorText { get; private set; }

    // The exposure check made just before this attempt. All null when none was made (the back-fill,
    // or an attempt stopped before it reached core banking).
    public string? ExposureMatchStatus { get; private set; }
    public int? ExposureOtherBorrowerFacilities { get; private set; }
    public int? ExposureOtherRelationships { get; private set; }
    public decimal? ExposureActiveDirectOutstanding { get; private set; }
    public decimal? ExposureActiveContingent { get; private set; }
    public string? ExposureError { get; private set; }

    private FacilityBookingAttempt() { }

    internal FacilityBookingAttempt(
        Guid creditFacilityId, int attemptNumber, DateTime attemptedAt, Guid? attemptedByUserId, string? attemptedBy,
        FacilityBookingOutcome outcome, long? cbsLoanId, string? cbsLoanAccountNumber, bool resumed, string? errorText,
        FacilityExposureResult? exposure)
    {
        CreditFacilityId = creditFacilityId;
        AttemptNumber = attemptNumber;
        AttemptedAt = attemptedAt;
        AttemptedByUserId = attemptedByUserId;
        AttemptedBy = Cap(attemptedBy, 100);
        Outcome = outcome;
        CbsLoanId = cbsLoanId;
        CbsLoanAccountNumber = cbsLoanAccountNumber;
        Resumed = resumed;
        ErrorText = Cap(errorText, 2000);

        if (exposure is not null)
        {
            ExposureMatchStatus = exposure.MatchStatus;
            ExposureOtherBorrowerFacilities = exposure.OtherBorrowerFacilities;
            ExposureOtherRelationships = exposure.OtherRelationships;
            ExposureActiveDirectOutstanding = exposure.ActiveDirectOutstanding;
            ExposureActiveContingent = exposure.ActiveContingentExposure;
            ExposureError = Cap(exposure.Error, 500);
        }
    }

    private static string? Cap(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
