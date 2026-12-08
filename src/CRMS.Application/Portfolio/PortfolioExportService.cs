using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Portfolio;

/// <summary>A report as rows and columns, with where it came from.</summary>
public sealed record PortfolioTable(string Title, IReadOnlyList<string> Headers, IReadOnlyList<object?[]> Rows, IReadOnlyList<(string Label, string Value)> About);

/// <summary>Writes a report as an Excel workbook: the table, and a sheet saying where its figures came from.</summary>
public interface IPortfolioSpreadsheetWriter
{
    byte[] Write(PortfolioTable table);
}

/// <summary>
/// What goes into a cell of an exported report (CRMS-LR-017 §16 controlled exports). A text that a spreadsheet would read as a formula
/// (starting =, +, -, @, a tab or a carriage return) is written with a leading apostrophe, so a borrower's name can never run as one.
/// Numbers and dates are written as themselves.
/// </summary>
public static class PortfolioCells
{
    public static string Safe(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        return text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
    }

    public static string Csv(object? value) => value switch
    {
        null => "",
        decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
        int or long => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        bool b => b ? "Yes" : "No",
        _ => Quote(Safe(value.ToString())),
    };

    private static string Quote(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static byte[] WriteCsv(PortfolioTable table)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", table.Headers.Select(h => Csv(h))));
        foreach (var row in table.Rows)
            sb.AppendLine(string.Join(",", row.Select(Csv)));
        return new UTF8Encoding(true).GetBytes(sb.ToString());
    }
}

/// <summary>
/// Portfolio, arrears and recovery report exports (CRMS-LR-017 §14, §16, §17). Asked for on a page, made by the background worker from one
/// snapshot with the filters, programmes and masking of the person who asked, and downloaded only by that person, through a signed link.
/// Each request, file and download is audited with the file's SHA-256 (DOD-12, PORT-026, PORT-030).
/// </summary>
public class PortfolioExportService
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly IPortfolioRepository _repo;
    private readonly PortfolioAccessService _access;
    private readonly IPortfolioSpreadsheetWriter _excel;
    private readonly ILogger<PortfolioExportService> _logger;

    public PortfolioExportService(IPortfolioRepository repo, PortfolioAccessService access, IPortfolioSpreadsheetWriter excel, ILogger<PortfolioExportService> logger)
    {
        _repo = repo;
        _access = access;
        _excel = excel;
        _logger = logger;
    }

    public async Task<ApplicationResult<PortfolioExportDto>> RequestAsync(PortfolioExportKind kind, PortfolioExportFormat format, PortfolioFilterInput filter,
        Guid userId, string userName, CancellationToken ct = default)
    {
        var report = $"Export:{kind}";
        var (scope, error) = await _access.ForReadAsync(userId, userName, report, filter, ct);
        if (scope is null) return ApplicationResult<PortfolioExportDto>.Failure(error!);
        if (!scope.CanExport)
        {
            await _access.DenyAsync(report, userId, userName, filter, PortfolioAccess.ExportNotAllowed, ct);
            return ApplicationResult<PortfolioExportDto>.Failure(PortfolioAccess.ExportNotAllowed);
        }
        var snapshot = await _repo.GetCurrentSnapshotAsync(filter.AsOf, ct);
        if (snapshot is null) return ApplicationResult<PortfolioExportDto>.Failure(PortfolioQueryService.NoSnapshot);
        var export = PortfolioExport.Request(kind, format, snapshot, JsonSerializer.Serialize(filter, Json), !scope.Unmasked, userId, userName, _access.UtcNow);
        await _repo.AddExportAsync(export, ct);
        await _repo.SaveAsync(ct);
        await _access.AuditAsync(export.Reference, PortfolioAuditAction.ExportRequested, userId, userName, filter, snapshot.SnapshotReference, "Requested",
            $"{kind} as {format}{(export.Masked ? ", identifiers masked" : "")}", ct: ct);
        return ApplicationResult<PortfolioExportDto>.Success(ToDto(export));
    }

    /// <summary>The worker's pass: makes each export still waiting. The requester's access is checked again first: a role or grant taken away
    /// since the request stops the file being made.</summary>
    public async Task<int> ProcessPendingAsync(int take = 10, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct)) return 0;
        var done = 0;
        foreach (var id in (await _repo.GetPendingExportsAsync(take, ct)).Select(e => e.Id).ToList())
        {
            var export = await _repo.GetExportAsync(id, ct);
            if (export is null || export.Status != PortfolioExportStatus.Pending) continue;
            try
            {
                var scope = await _access.ScopeAsync(export.RequestedByUserId, ct);
                var filter = JsonSerializer.Deserialize<PortfolioFilterInput>(export.FiltersJson, Json) ?? PortfolioFilterInput.None;
                if (!scope.CanExport || (!string.IsNullOrWhiteSpace(filter.Programme) && !scope.Allows(filter.Programme)))
                {
                    export.Failed(PortfolioAccess.ExportNotAllowed, _access.UtcNow);
                }
                else
                {
                    var snapshot = await _repo.GetSnapshotAsync(export.PortfolioSnapshotId, ct)
                                   ?? throw new InvalidOperationException("The snapshot has gone.");
                    var table = await BuildAsync(export.Kind, snapshot, filter, scope, ct);
                    if (table.Rows.Count > PortfolioExport.MaxRows)
                        export.Failed($"The report has {table.Rows.Count} rows, more than {PortfolioExport.MaxRows}. Narrow it with the filters.", _access.UtcNow);
                    else
                    {
                        var bytes = export.Format == PortfolioExportFormat.Excel ? _excel.Write(table) : PortfolioCells.WriteCsv(table);
                        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                        var ext = export.Format == PortfolioExportFormat.Excel ? "xlsx" : "csv";
                        export.Ready($"{export.Kind.ToString().ToLowerInvariant()}-{snapshot.AsOfDate:yyyyMMdd}-{export.Reference}.{ext}",
                            export.Format == PortfolioExportFormat.Excel ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "text/csv",
                            bytes, sha, table.Rows.Count, _access.UtcNow);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Portfolio export {Reference} failed", export.Reference);
                export.Failed("The report could not be made: " + ex.Message, _access.UtcNow);
            }
            await _repo.SaveAsync(ct);
            await _access.AuditAsync(export.Reference, PortfolioAuditAction.ExportGenerated, export.RequestedByUserId, export.RequestedBy, null,
                export.SnapshotReference, export.Status.ToString(), export.Error, export.RowCount, export.Sha256, ct);
            done++;
        }
        return done;
    }

    public async Task<ApplicationResult<List<PortfolioExportDto>>> GetMyExportsAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct)) return ApplicationResult<List<PortfolioExportDto>>.Failure(PortfolioAccessService.NotEnabled);
        return ApplicationResult<List<PortfolioExportDto>>.Success((await _repo.GetExportsOfUserAsync(userId, 50, ct)).Select(ToDto).ToList());
    }

    /// <summary>The file, for the person who asked for it only, while they still may export.</summary>
    public async Task<ApplicationResult<PortfolioExportFileDto>> DownloadAsync(Guid exportId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct)) return ApplicationResult<PortfolioExportFileDto>.Failure(PortfolioAccessService.NotEnabled);
        var export = await _repo.GetExportAsync(exportId, ct);
        var scope = await _access.ScopeAsync(userId, ct);
        if (export is null || export.RequestedByUserId != userId || !scope.CanExport)
        {
            await _access.DenyAsync("Export download", userId, userName, new { exportId }, PortfolioAccess.ExportNotAllowed, ct);
            return ApplicationResult<PortfolioExportFileDto>.Failure("Export not found.");
        }
        if (export.Status != PortfolioExportStatus.Ready || export.Content is null)
            return ApplicationResult<PortfolioExportFileDto>.Failure("This export is not ready.");
        export.Downloaded();
        await _repo.SaveAsync(ct);
        await _access.AuditAsync(export.Reference, PortfolioAuditAction.ExportDownloaded, userId, userName, null, export.SnapshotReference, "Downloaded",
            export.FileName, export.RowCount, export.Sha256, ct);
        return ApplicationResult<PortfolioExportFileDto>.Success(new PortfolioExportFileDto(export.FileName!, export.ContentType!, export.Content, export.Sha256!));
    }

    /// <summary>The report's rows from one snapshot, for one reader: filtered, limited to their programmes, identifiers masked unless they may see them.</summary>
    public async Task<PortfolioTable> BuildAsync(PortfolioExportKind kind, PortfolioReportingSnapshot snapshot, PortfolioFilterInput filter, PortfolioScope scope,
        CancellationToken ct = default)
    {
        var rowFilter = filter.ToRowFilter(PortfolioAccessService.Allowed(scope));
        var about = new List<(string, string)>
        {
            ("Report", kind.ToString()),
            ("Snapshot", snapshot.SnapshotReference),
            ("As of", snapshot.AsOfDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
            ("Figures read (UTC)", snapshot.ExtractedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            ("Source", "Core banking, as last read by the CRMS"),
            ("Source watermark (core banking transaction id)", snapshot.SourceWatermark?.ToString(CultureInfo.InvariantCulture) ?? "none"),
            ("Policy", snapshot.PolicyVersion),
            ("Reconciliation", snapshot.ReconciliationStatus.ToString()),
            ("Filters", PortfolioAccessService.Filters(filter) ?? "none"),
            ("Programmes", scope.AllProgrammes ? "All" : string.Join(", ", scope.Programmes.Order())),
            ("Identifiers", scope.Unmasked ? "In full" : "Masked to the last four characters"),
        };
        if (kind == PortfolioExportKind.Recovery)
        {
            var rec = await _repo.GetRecoveryRowsAsync(snapshot.Id, rowFilter, ct);
            string[] headers = ["Snapshot", "As of", "Period", "Facility", "Programme", "Product", "Season", "State", "Branch", "Commodity", "Borrower", "Borrower id",
                "Recovery officer", "Currency", "Cash", "Debit", "Grain", "Unattributed", "Of which mixed", "Reversed", "Net recovered", "Written off",
                "Principal", "Interest", "Charges", "Pending", "Unapplied", "Due in period", "Paid against due", "Lifetime net recovered"];
            var rows = rec.OrderBy(r => r.FacilityReference).Select(r => new object?[]
            {
                snapshot.SnapshotReference, snapshot.AsOfDate, r.ReportingPeriod, r.FacilityReference, r.Programme, r.ProductCode, r.Season, r.State, r.BranchName,
                r.Commodity, r.BorrowerName, scope.Show(r.BorrowerPartyId), r.RecoveryOfficerName, r.Currency, r.CashRecovered, r.DebitRecovered, r.GrainRecovered,
                r.UnattributedRecovered, r.MixedComponentRecovered, r.ReversedRecoveries, r.NetRecovered, r.WrittenOff, r.PrincipalRecovered, r.InterestRecovered,
                r.ChargesRecovered, r.PendingAmount, r.UnappliedAmount, r.DueInPeriod, r.PaidAgainstDueInPeriod, r.LifetimeNetRecovered,
            }).ToList();
            return new PortfolioTable("Recovery", headers, rows, about);
        }

        var risk = await _repo.GetRiskRowsAsync(snapshot.Id, rowFilter, ct);
        if (kind == PortfolioExportKind.Arrears)
            risk = risk.Where(r => r.DaysPastDue > 0 || r.InGrace).OrderByDescending(r => r.DaysPastDue).ThenBy(r => r.FacilityReference).ToList();
        else
            risk = risk.OrderBy(r => r.Programme).ThenBy(r => r.FacilityReference).ToList();
        string[] h = ["Snapshot", "As of", "Facility", "Track", "Programme", "Product", "Season", "State", "LGA", "Region", "Branch", "Commodity", "Borrower",
            "Borrower id", "Legal borrower", "Currency", "Facility status", "Counted as", "Opening", "Approved limit", "Drawn principal", "Undrawn commitment",
            "Outstanding principal", "Interest unpaid", "Charges unpaid", "Total obligation", "Amount due", "Amount overdue", "Unassigned programme financing",
            "Days past due", "Band", "In grace", "Oldest unpaid due date", "Effective due date", "Next due date", "Next due amount", "Maturity",
            "Core banking loan", "Figures read (UTC)", "Reconciliation", "Open exceptions", "Stale"];
        var data = risk.Select(r => new object?[]
        {
            snapshot.SnapshotReference, snapshot.AsOfDate, r.FacilityReference, r.Track.ToString(), r.Programme, r.ProductCode, r.Season, r.State, r.Lga, r.Region,
            r.BranchName, r.Commodity, r.BorrowerName, scope.Show(r.BorrowerPartyId), r.LegalBorrowerBasis, r.Currency, r.FacilityStatus.ToString(),
            r.ExposureStatus.ToString(), r.OpeningStatus.ToString(), r.ApprovedLimit, r.DrawnPrincipal, r.UndrawnCommitment, r.OutstandingPrincipal,
            r.InterestOutstanding, r.ChargesOutstanding, r.TotalObligation, r.AmountDue, r.AmountOverdue, r.ContingentUnassigned, r.DaysPastDue,
            r.RiskClassification, r.InGrace, r.OldestUnpaidDueDate, r.EffectiveDueDate, r.NextDueDate, r.NextDueAmount, r.MaturityDate, r.CbsLoanId,
            r.ProjectionAsOf, r.SourceReconciliationStatus?.ToString(), r.OpenExceptionCount, r.IsStale,
        }).ToList();
        return new PortfolioTable(kind == PortfolioExportKind.Arrears ? "Arrears" : "Portfolio", h, data, about);
    }

    public static PortfolioExportDto ToDto(PortfolioExport e) => new(e.Id, e.Reference, e.Kind.ToString(), e.Format.ToString(), e.SnapshotReference,
        e.Status.ToString(), e.RequestedAt, e.CompletedAt, e.RowCount, e.FileName, e.Sha256, e.Masked, e.Error);
}
