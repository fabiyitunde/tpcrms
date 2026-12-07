using CRMS.Application.Common;
using CRMS.Application.OfferLetter.Interfaces;
using CRMS.Application.OfferLetter.Services;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using OL = CRMS.Domain.Aggregates.OfferLetter;

namespace CRMS.Application.OfferLetter.Queries;

/// <summary>A document to hand the officer: its bytes and the name to save it under.</summary>
public record OfferDocumentFile(byte[] Bytes, string FileName);

/// <summary>
/// The amortisation schedule of a corporate offer letter (the CoreBankingScheduleDownload switch,
/// CRMSQA#8). The download used to recalculate the CRMS's estimate every time, with no product, and
/// print the letter's source beside it, so a letter built on core banking's schedule came with a
/// download that was neither core banking's nor said to be an estimate.
/// <para>
/// Now: the schedule saved with the letter, which is the one the customer was given; failing that,
/// core banking's schedule for the same product, customer and terms, labelled by where it actually
/// came from.
/// </para>
/// </summary>
public record DownloadOfferScheduleQuery(Guid OfferLetterId, string BankName = "The Bank", string BranchName = "")
    : IRequest<ApplicationResult<OfferDocumentFile>>;

public class DownloadOfferScheduleHandler
    : IRequestHandler<DownloadOfferScheduleQuery, ApplicationResult<OfferDocumentFile>>
{
    internal const string Container = "amortisationschedules";

    private readonly IOfferLetterRepository _offerLetters;
    private readonly ILoanApplicationRepository _loanApps;
    private readonly ILoanProductRepository _products;
    private readonly IFineractDirectService _fineract;
    private readonly IAmortisationSchedulePdfGenerator _generator;
    private readonly IFileStorageService _storage;
    private readonly IFinancialSwitches? _switches;
    private readonly ILogger<DownloadOfferScheduleHandler>? _logger;

    public DownloadOfferScheduleHandler(
        IOfferLetterRepository offerLetters,
        ILoanApplicationRepository loanApps,
        ILoanProductRepository products,
        IFineractDirectService fineract,
        IAmortisationSchedulePdfGenerator generator,
        IFileStorageService storage,
        IFinancialSwitches? switches = null,
        ILogger<DownloadOfferScheduleHandler>? logger = null)
    {
        _offerLetters = offerLetters;
        _loanApps = loanApps;
        _products = products;
        _fineract = fineract;
        _generator = generator;
        _storage = storage;
        _switches = switches;
        _logger = logger;
    }

    public async Task<ApplicationResult<OfferDocumentFile>> Handle(DownloadOfferScheduleQuery request, CancellationToken ct = default)
    {
        var letter = await _offerLetters.GetByIdAsync(request.OfferLetterId, ct);
        if (letter is null)
            return ApplicationResult<OfferDocumentFile>.Failure("Offer letter not found.");

        var fileName = $"AmortisationSchedule_{letter.ApplicationNumber}_v{letter.Version}.pdf";

        var saved = await OfferDocumentStore.ReadIssuedAsync(_storage, letter.ScheduleStoragePath, Container,
            letter.ApplicationNumber, $"AmortisationSchedule_{letter.ApplicationNumber}_v{letter.Version}_", _logger, ct);
        if (saved is not null)
            return ApplicationResult<OfferDocumentFile>.Success(new OfferDocumentFile(saved, fileName));

        // Nothing was saved with this letter: ask core banking for the same loan, as the letter did.
        var loanApp = await _loanApps.GetByIdAsync(letter.LoanApplicationId, ct);
        var product = loanApp is null ? null : await _products.GetByIdAsync(loanApp.LoanProductId, ct);
        var productId = product?.FineractProductId ?? 0;
        long clientId = 0;
        if (productId > 0 && !string.IsNullOrWhiteSpace(loanApp?.AccountNumber))
        {
            var account = await _fineract.GetNampBoaAccountAsync(loanApp.AccountNumber, ct);
            if (account.IsSuccess)
                clientId = account.Value.ClientId;
        }

        var scheduleResult = await _fineract.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(
            ClientId: clientId,
            ProductId: productId,
            Principal: letter.ApprovedAmount,
            TenorMonths: letter.ApprovedTenorMonths,
            InterestRatePerAnnum: letter.ApprovedInterestRate,
            ExpectedDisbursementDate: letter.ExpectedDisbursementDate ?? DateTime.Today.AddDays(14)), ct);
        if (scheduleResult.IsFailure)
            return ApplicationResult<OfferDocumentFile>.Failure($"Could not calculate the repayment schedule: {scheduleResult.Error}");

        var schedule = scheduleResult.Value;
        FineractLoanProduct? coreProduct = null;
        var methodWording = await _switches.SwitchedOnAsync(FinancialSwitchNames.ProductMethodWording, ct);
        var indicative = await IndicativePreview.NoticeAsync(_switches, ct);
        if (methodWording && productId > 0)
        {
            var read = await _fineract.GetLoanProductAsync(productId, ct);
            coreProduct = read.IsSuccess ? read.Value : null;
        }
        var wording = OfferScheduleWording.For(methodWording, coreProduct, schedule);
        // Labelled by where this schedule came from, never by the letter's source: the two can differ.
        var source = methodWording ? wording.ScheduleSource : schedule.SourceLabel;
        var average = schedule.Installments.Count > 0 ? schedule.Installments.Average(i => i.TotalDue) : 0m;

        var data = new OfferLetterData(
            ApplicationNumber: letter.ApplicationNumber,
            GeneratedDate: DateTime.UtcNow,
            CustomerName: letter.CustomerName,
            CustomerAddress: "",
            ProductName: letter.ProductName,
            ApprovedAmount: letter.ApprovedAmount,
            Currency: "NGN",
            TenorMonths: letter.ApprovedTenorMonths,
            InterestRatePerAnnum: letter.ApprovedInterestRate,
            RepaymentFrequency: wording.RepaymentFrequency,
            AmortizationMethod: wording.AmortizationMethod,
            RepaymentSchedule: schedule.Installments.Select(i => new ScheduleInstallmentData(
                i.PeriodNumber, i.DueDate, i.PrincipalDue, i.InterestDue, i.TotalDue, i.OutstandingBalance)).ToList(),
            TotalPrincipal: schedule.TotalPrincipal,
            TotalInterest: schedule.TotalInterest,
            TotalRepayment: schedule.TotalRepayment,
            MonthlyInstallment: Math.Round(average, 2),
            Conditions: [],
            BankName: request.BankName,
            BranchName: request.BranchName,
            ScheduleSource: source,
            Version: letter.Version,
            EstimateNotice: schedule.FromCoreBanking ? null : RepaymentMethodWording.EstimateNotice,
            IndicativeNotice: indicative);

        var bytes = await _generator.GenerateAsync(data, ct);
        return ApplicationResult<OfferDocumentFile>.Success(new OfferDocumentFile(bytes, fileName));
    }
}

/// <summary>
/// The Key Facts Statement issued with a corporate offer letter (the StoredKfsDownload financial switch,
/// CRMSQA#8). The download used to rebuild a KFS from the letter with no fees and an effective rate
/// worked out differently from the one issued, so the two could disagree. Now it serves the KFS
/// saved when the offer was made, and says so when there is none rather than inventing figures.
/// </summary>
public record DownloadOfferKfsQuery(Guid OfferLetterId) : IRequest<ApplicationResult<OfferDocumentFile>>;

public class DownloadOfferKfsHandler : IRequestHandler<DownloadOfferKfsQuery, ApplicationResult<OfferDocumentFile>>
{
    internal const string Container = "kfs";

    private readonly IOfferLetterRepository _offerLetters;
    private readonly IFileStorageService _storage;
    private readonly ILogger<DownloadOfferKfsHandler>? _logger;

    public DownloadOfferKfsHandler(IOfferLetterRepository offerLetters, IFileStorageService storage,
        ILogger<DownloadOfferKfsHandler>? logger = null)
    {
        _offerLetters = offerLetters;
        _storage = storage;
        _logger = logger;
    }

    public async Task<ApplicationResult<OfferDocumentFile>> Handle(DownloadOfferKfsQuery request, CancellationToken ct = default)
    {
        var letter = await _offerLetters.GetByIdAsync(request.OfferLetterId, ct);
        if (letter is null)
            return ApplicationResult<OfferDocumentFile>.Failure("Offer letter not found.");

        var saved = await OfferDocumentStore.ReadIssuedAsync(_storage, letter.KfsStoragePath, Container,
            letter.ApplicationNumber, $"KFS_{letter.ApplicationNumber}_v{letter.Version}_", _logger, ct);
        if (saved is null)
            return ApplicationResult<OfferDocumentFile>.Failure(
                "The Key Facts Statement issued with this offer letter could not be found. Generate the offer letter again to issue a new one.");

        return ApplicationResult<OfferDocumentFile>.Success(
            new OfferDocumentFile(saved, $"KeyFactsStatement_{letter.ApplicationNumber}_v{letter.Version}.pdf"));
    }
}

/// <summary>Reads a document issued with an offer letter from storage.</summary>
internal static class OfferDocumentStore
{
    /// <summary>
    /// The document at <paramref name="recordedPath"/>; for a letter issued before paths were recorded,
    /// the newest file in the application's folder whose name starts <paramref name="fileNamePrefix"/>
    /// (the generator names them by application, version and time). Null when there is neither.
    /// </summary>
    public static async Task<byte[]?> ReadIssuedAsync(IFileStorageService storage, string? recordedPath, string container,
        string applicationNumber, string fileNamePrefix, ILogger? logger, CancellationToken ct)
    {
        var path = recordedPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            try
            {
                var files = await storage.ListFilesAsync(container, applicationNumber, ct);
                path = files
                    .Where(f => Path.GetFileName(f).StartsWith(fileNamePrefix, StringComparison.Ordinal))
                    .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
                    .FirstOrDefault();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Could not list {Container} for {ApplicationNumber}", container, applicationNumber);
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return await storage.DownloadAsync(path, ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not read the issued document {Path}", path);
            return null;
        }
    }
}
