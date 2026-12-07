using CRMS.Application.Common;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>
/// The database guard that holds an RH-SHF case to one booked loan per cycle (CRMSQA#7): the unique
/// index IX_RhshfDisbursements_Profile_BookedCycle. The migration that adds it skips it when the
/// environment already holds two Booked rows for one case and cycle, since migrations never change
/// data. This reports whether the guard is in place and, if not, which cases stand in its way.
/// </summary>
public sealed record RhshfBookingGuardStatus(
    bool? IndexPresent,
    IReadOnlyList<RhshfDuplicateBooking> Duplicates,
    string? CheckError = null)
{
    public const string IndexName = "IX_RhshfDisbursements_Profile_BookedCycle";

    public const string DuplicatesWarning =
        "Duplicate RH-SHF bookings found; the one-booking-per-cycle guard is not active until they are resolved.";

    public const string IndexMissingWarning =
        "The one-booking-per-cycle guard on RH-SHF bookings is not in the database. No duplicate bookings remain, " +
        "so it can be created now with the statement in the deploy check list.";

    /// <summary>What an administrator should be told, or null when all is well (or could not be told).</summary>
    public string? Warning =>
        Duplicates.Count > 0 ? DuplicatesWarning
        : IndexPresent == false ? IndexMissingWarning
        : null;

    /// <summary>One line naming every case involved, for the startup log.</summary>
    public string DescribeDuplicates() => string.Join("; ", Duplicates.Select(d =>
        $"{d.Reference ?? "(no reference)"} profile {d.RhshfCreditProfileId} cycle {d.CycleNumber}: {d.BookedRows} booked rows"));
}

/// <summary>A case and cycle holding more than one Booked disbursement row.</summary>
public sealed record RhshfDuplicateBooking(Guid RhshfCreditProfileId, string? Reference, int CycleNumber, int BookedRows);

/// <summary>Reads the guard's state from the database. Read-only.</summary>
public interface IRhshfBookingGuardProbe
{
    Task<RhshfBookingGuardStatus> CheckAsync(CancellationToken ct = default);
}

public record GetRhshfBookingGuardStatusQuery : IRequest<ApplicationResult<RhshfBookingGuardStatus>>;

public class GetRhshfBookingGuardStatusHandler : IRequestHandler<GetRhshfBookingGuardStatusQuery, ApplicationResult<RhshfBookingGuardStatus>>
{
    private readonly IRhshfBookingGuardProbe _probe;

    public GetRhshfBookingGuardStatusHandler(IRhshfBookingGuardProbe probe) => _probe = probe;

    public async Task<ApplicationResult<RhshfBookingGuardStatus>> Handle(GetRhshfBookingGuardStatusQuery request, CancellationToken ct = default)
        => ApplicationResult<RhshfBookingGuardStatus>.Success(await _probe.CheckAsync(ct));
}

public static class RhshfBookingGuardStartupCheck
{
    /// <summary>
    /// Run once at startup, after migrations: logs a warning naming the cases when the guard is not
    /// active. Never stops the application from starting.
    /// </summary>
    public static async Task LogAsync(IRhshfBookingGuardProbe probe, ILogger logger, CancellationToken ct = default)
    {
        try
        {
            var status = await probe.CheckAsync(ct);
            if (status.Duplicates.Count > 0)
                logger.LogWarning("{Warning} Index {Index} present: {Present}. Cases: {Cases}",
                    RhshfBookingGuardStatus.DuplicatesWarning, RhshfBookingGuardStatus.IndexName,
                    status.IndexPresent?.ToString() ?? "unknown", status.DescribeDuplicates());
            else if (status.IndexPresent == false)
                logger.LogWarning("{Warning} Index {Index} is missing.", RhshfBookingGuardStatus.IndexMissingWarning, RhshfBookingGuardStatus.IndexName);
            else if (status.CheckError is not null)
                logger.LogWarning("Could not check the RH-SHF one-booking-per-cycle guard: {Error}", status.CheckError);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check the RH-SHF one-booking-per-cycle guard.");
        }
    }
}
