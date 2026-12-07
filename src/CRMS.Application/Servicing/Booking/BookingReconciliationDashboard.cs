using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Application.Servicing.Booking;

/// <summary>
/// One line of the booking reconciliation dashboard (CRMS-LR-003 FR-017): what it is about, and for every
/// exception the responsible system, the owner, the reason and the next action.
/// </summary>
public record BookingDashboardRow(
    FacilityTrack Track,
    Guid? FacilityId,
    string Reference,
    string Borrower,
    string? Programme,
    string Currency,
    decimal? Amount,
    string Status,
    string ResponsibleSystem,
    string Owner,
    string Reason,
    string NextAction,
    DateTime? Since,
    Guid? BookingRequestId = null,
    Guid? DrawdownId = null,
    Guid? SourceId = null,
    string? Waiting = null);

/// <summary>The ten views FR-017 names, each a list of rows.</summary>
public record BookingReconciliationDashboard(
    bool Enabled,
    IReadOnlyList<BookingDashboardRow> OffersAwaitingBooking,
    IReadOnlyList<BookingDashboardRow> RequestsAwaitingApproval,
    IReadOnlyList<BookingDashboardRow> AwaitingCoreBanking,
    IReadOnlyList<BookingDashboardRow> ConfirmedBooked,
    IReadOnlyList<BookingDashboardRow> ApprovedUndrawn,
    IReadOnlyList<BookingDashboardRow> UtilisationAwaitingReconciliation,
    IReadOnlyList<BookingDashboardRow> DuplicateBookingExceptions,
    IReadOnlyList<BookingDashboardRow> UnmatchedCoreBankingLoans,
    IReadOnlyList<BookingDashboardRow> ProgrammeDiscrepancies,
    IReadOnlyList<BookingDashboardRow> FailedOrUncertain)
{
    public static readonly BookingReconciliationDashboard Off = new(false, [], [], [], [], [], [], [], [], [], []);
}

/// <summary>Reads the dashboard's ten views straight from the database, read only (Infrastructure).</summary>
public interface IBookingReconciliationReader
{
    Task<BookingReconciliationDashboard> ReadAsync(int take, CancellationToken ct = default);
}

/// <summary>The booking reconciliation dashboard; needs FacilityBookingReconciliation on.</summary>
public record GetBookingReconciliationDashboardQuery(int Take = 100) : IRequest<ApplicationResult<BookingReconciliationDashboard>>;

public class GetBookingReconciliationDashboardHandler : IRequestHandler<GetBookingReconciliationDashboardQuery, ApplicationResult<BookingReconciliationDashboard>>
{
    private readonly IBookingReconciliationReader _reader;
    private readonly IFinancialSwitches _switches;

    public GetBookingReconciliationDashboardHandler(IBookingReconciliationReader reader, IFinancialSwitches switches)
    {
        _reader = reader;
        _switches = switches;
    }

    public async Task<ApplicationResult<BookingReconciliationDashboard>> Handle(GetBookingReconciliationDashboardQuery request, CancellationToken ct = default)
    {
        if (!await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityBookingReconciliation, ct))
            return ApplicationResult<BookingReconciliationDashboard>.Success(BookingReconciliationDashboard.Off);
        return ApplicationResult<BookingReconciliationDashboard>.Success(await _reader.ReadAsync(Math.Clamp(request.Take, 1, 500), ct));
    }
}

/// <summary>Who owns what, and what to do next, for each kind of line (FR-017).</summary>
public static class BookingDashboardText
{
    public const string Crms = "CRMS";
    public const string CoreBanking = "Core banking";
    public const string Portal = "RH-SHF portal";
    public const string BookingOfficer = "Booking officer";
    public const string BookingChecker = "GM Finance (booking checker)";
    public const string FinancialControl = "Financial Control";

    public static (string System, string Owner, string Reason, string Next) ForFacility(CreditFacility f) => f.Status switch
    {
        CreditFacilityStatus.PendingReconciliation => (CoreBanking, BookingOfficer,
            "Core banking did not confirm whether the booking took effect.",
            "Read the loan back from core banking (Resolve). Never book it again."),
        CreditFacilityStatus.BookingFailed => (CoreBanking, BookingOfficer,
            f.Attempts.OrderByDescending(a => a.AttemptNumber).FirstOrDefault()?.ErrorText ?? "Core banking refused the booking.",
            "Put the cause right, then book again from the case: the same reference is sent."),
        CreditFacilityStatus.BookingPending => (CoreBanking, BookingOfficer,
            "Core banking holds the loan but has not disbursed it, or holds a step for its own approval.",
            "Have the step approved in core banking, then book again from the case to continue the same loan."),
        _ => (Crms, BookingOfficer, f.Status.ToString(), "None."),
    };
}
