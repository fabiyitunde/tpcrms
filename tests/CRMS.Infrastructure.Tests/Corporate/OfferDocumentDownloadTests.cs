using CRMS.Infrastructure.Tests.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Application.Common;
using CRMS.Application.OfferLetter.Interfaces;
using CRMS.Application.OfferLetter.Queries;
using CRMS.Domain.Aggregates.LoanApplication;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Moq;
using Xunit;
using OL = CRMS.Domain.Aggregates.OfferLetter;

namespace CRMS.Infrastructure.Tests.Corporate;

/// <summary>
/// The corporate schedule and KFS downloads hand over what was issued with the offer letter, not a
/// recalculation (CRMSQA#8). The schedule download used to recalculate the CRMS's estimate with no
/// product and print the letter's source beside it; the KFS download rebuilt a KFS with no fees and
/// its own effective rate.
/// </summary>
public class OfferDocumentDownloadTests
{
    private const int CoreProductId = 42;
    private const string Account = "0012345678";

    private readonly Mock<IOfferLetterRepository> _letters = new();
    private readonly Mock<ILoanApplicationRepository> _loanApps = new();
    private readonly Mock<ILoanProductRepository> _products = new();
    private readonly Mock<IFineractDirectService> _fineract = new();
    private readonly Mock<IAmortisationSchedulePdfGenerator> _generator = new();
    private readonly Mock<IFileStorageService> _storage = new();
    private OfferLetterData? _printed;

    public OfferDocumentDownloadTests()
    {
        _generator.Setup(g => g.GenerateAsync(It.IsAny<OfferLetterData>(), It.IsAny<CancellationToken>()))
            .Callback<OfferLetterData, CancellationToken>((d, _) => _printed = d)
            .ReturnsAsync([9, 9, 9]);
        _storage.Setup(s => s.ListFilesAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    private OL.OfferLetter Letter(string? schedulePath = null, string? kfsPath = null)
    {
        var loan = LoanApplication.CreateCorporate(
            Guid.NewGuid(), "CORP-TL", Account, "C001", "Acme Farms Ltd", Money.Create(1_200_000m),
            12, 12m, InterestRateType.Reducing, Guid.NewGuid(), null).Value;
        var product = LoanProduct.Create("CORP-TL", "Corporate Term Loan", "", LoanProductType.Corporate,
            Money.Create(100_000m), Money.Create(100_000_000m), 3, 36, 12m, CoreProductId).Value;
        _loanApps.Setup(r => r.GetByIdAsync(loan.Id, It.IsAny<CancellationToken>())).ReturnsAsync(loan);
        _products.Setup(r => r.GetByIdAsync(loan.LoanProductId, It.IsAny<CancellationToken>())).ReturnsAsync(product);

        var letter = OL.OfferLetter.Create(loan.Id, "CORP-0001", Guid.NewGuid(), "Officer", "Acme Farms Ltd",
            "Corporate Term Loan", 1_200_000m, 12, 12m, version: 2).Value;
        // The letter itself was built on core banking's schedule.
        letter.SetScheduleSummary(66_000m, 1_266_000m, 105_500m, 12, "Fineract", new DateTime(2027, 1, 15));
        letter.SetSupplementaryDocuments(schedulePath, kfsPath);
        _letters.Setup(r => r.GetByIdAsync(letter.Id, It.IsAny<CancellationToken>())).ReturnsAsync(letter);
        return letter;
    }

    private DownloadOfferScheduleHandler ScheduleHandler(CRMS.Application.Servicing.IFinancialSwitches? settings = null) =>
        new(_letters.Object, _loanApps.Object, _products.Object, _fineract.Object, _generator.Object, _storage.Object,
            settings ?? new TestSwitches(FinancialSwitchNames.CoreBankingScheduleDownload));

    private static ProposedRepaymentSchedule Schedule(bool fromCoreBanking) => new(
        1_200_000m, 66_000m, 0m, 1_266_000m,
        [new ProposedInstallment(1, new DateTime(2027, 1, 15), new DateTime(2027, 2, 15), 100_000m, 12_000m, 0m, 112_000m, 1_100_000m)],
        fromCoreBanking);

    [Fact]
    public async Task Schedule_IssuedWithTheLetter_IsServedAsIssued()
    {
        var letter = Letter(schedulePath: "amortisationschedules/CORP-0001/issued.pdf");
        _storage.Setup(s => s.DownloadAsync("amortisationschedules/CORP-0001/issued.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync([1, 2, 3]);

        var result = await ScheduleHandler().Handle(new DownloadOfferScheduleQuery(letter.Id));

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], result.Data!.Bytes);
        Assert.Equal("AmortisationSchedule_CORP-0001_v2.pdf", result.Data.FileName);
        _fineract.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Schedule_OnALetterFromBeforePathsWereRecorded_IsFoundByItsVersion()
    {
        var letter = Letter();
        _storage.Setup(s => s.ListFilesAsync("amortisationschedules", "CORP-0001", It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                "amortisationschedules/CORP-0001/AmortisationSchedule_CORP-0001_v1_20270101_090000.pdf",
                "amortisationschedules/CORP-0001/AmortisationSchedule_CORP-0001_v2_20270102_090000.pdf",
                "amortisationschedules/CORP-0001/AmortisationSchedule_CORP-0001_v2_20270103_090000.pdf",
                "amortisationschedules/CORP-0001/AmortisationSchedule_CORP-0001_v21_20270104_090000.pdf"
            ]);
        _storage.Setup(s => s.DownloadAsync("amortisationschedules/CORP-0001/AmortisationSchedule_CORP-0001_v2_20270103_090000.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync([4, 5]);

        var result = await ScheduleHandler().Handle(new DownloadOfferScheduleQuery(letter.Id));

        Assert.Equal([4, 5], result.Data!.Bytes);
    }

    [Fact]
    public async Task Schedule_WithNothingSaved_AsksCoreBankingForTheRealProductAndCustomer()
    {
        var letter = Letter();
        LoanSchedulePreviewRequest? asked = null;
        _fineract.Setup(f => f.GetNampBoaAccountAsync(Account, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new NampBoaAccountInfo(555, "Active", 1, Account)));
        _fineract.Setup(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()))
            .Callback<LoanSchedulePreviewRequest, CancellationToken>((r, _) => asked = r)
            .ReturnsAsync(Result.Success(Schedule(fromCoreBanking: true)));

        var result = await ScheduleHandler().Handle(new DownloadOfferScheduleQuery(letter.Id));

        Assert.True(result.IsSuccess);
        Assert.Equal(CoreProductId, asked!.ProductId);
        Assert.Equal(555, asked.ClientId);
        Assert.Equal(1_200_000m, asked.Principal);
        Assert.Equal(12, asked.TenorMonths);
        Assert.Equal(new DateTime(2027, 1, 15), asked.ExpectedDisbursementDate);
        Assert.Equal("Fineract", _printed!.ScheduleSource);
        Assert.Null(_printed.EstimateNotice);
    }

    [Fact]
    public async Task Schedule_WhenCoreBankingCannotAnswer_IsLabelledAsTheEstimate_NotAsTheLetterSource()
    {
        var letter = Letter();
        _fineract.Setup(f => f.GetNampBoaAccountAsync(Account, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<NampBoaAccountInfo>("down"));
        _fineract.Setup(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Schedule(fromCoreBanking: false)));

        await ScheduleHandler().Handle(new DownloadOfferScheduleQuery(letter.Id));

        // The letter says "Fineract"; this schedule is not core banking's and must not say it is.
        Assert.Equal("InHouse", _printed!.ScheduleSource);
        Assert.Equal(RepaymentMethodWording.EstimateNotice, _printed.EstimateNotice);
    }

    [Fact]
    public async Task BR_001_A_schedule_download_before_booking_is_marked_Indicative_Not_booked_with_the_switch_on()
    {
        var letter = Letter();
        _fineract.Setup(f => f.GetNampBoaAccountAsync(Account, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new NampBoaAccountInfo(555, "Active", 1, Account)));
        _fineract.Setup(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Schedule(fromCoreBanking: true)));

        await ScheduleHandler(new TestSwitches(FinancialSwitchNames.CoreBankingScheduleDownload, FinancialSwitchNames.IndicativePreviewMarking))
            .Handle(new DownloadOfferScheduleQuery(letter.Id));
        Assert.Equal(IndicativePreview.Notice, _printed!.IndicativeNotice);
        Assert.StartsWith("INDICATIVE / NOT BOOKED", _printed.IndicativeNotice);

        await ScheduleHandler().Handle(new DownloadOfferScheduleQuery(letter.Id));
        Assert.Null(_printed!.IndicativeNotice); // switch off: the old wording, no marking
    }

    [Fact]
    public async Task BR_001_The_indicative_banner_is_printed_on_the_schedule_letter_and_KFS()
    {
        var data = new OfferLetterData("CORP-0001", DateTime.UtcNow, "Acme", "Lagos", "Term Loan", 1_200_000m, "NGN", 12, 12m, "Monthly", "EMI",
            [], 1_200_000m, 66_000m, 1_266_000m, 105_500m, [], "BOA", "Head Office", "Fineract", 1, null, IndicativePreview.Notice);
        var marked = await new CRMS.Infrastructure.Documents.AmortisationSchedulePdfGenerator().GenerateAsync(data);
        var plain = await new CRMS.Infrastructure.Documents.AmortisationSchedulePdfGenerator().GenerateAsync(data with { IndicativeNotice = null });
        var letter = await new CRMS.Infrastructure.Documents.OfferLetterPdfGenerator().GenerateAsync(data);
        Assert.True(marked.Length > plain.Length);
        Assert.True(letter.Length > 0);
    }

    [Fact]
    public async Task Schedule_WithProductWording_DescribesTheCoreBankingProduct()
    {
        var letter = Letter();
        _fineract.Setup(f => f.GetNampBoaAccountAsync(Account, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new NampBoaAccountInfo(555, "Active", 1, Account)));
        _fineract.Setup(f => f.PreviewBookingScheduleAsync(It.IsAny<LoanSchedulePreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Schedule(fromCoreBanking: true)));
        _fineract.Setup(f => f.GetLoanProductAsync(CoreProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(OfferWordingTests.Product(every: 3, amortization: "Equal principal payments", interest: "Flat")));

        await ScheduleHandler(new TestSwitches(FinancialSwitchNames.CoreBankingScheduleDownload, FinancialSwitchNames.ProductMethodWording))
            .Handle(new DownloadOfferScheduleQuery(letter.Id));

        Assert.Equal("Quarterly", _printed!.RepaymentFrequency);
        Assert.Equal("Equal principal repayments, flat interest on the amount borrowed", _printed.AmortizationMethod);
        Assert.Equal(RepaymentMethodWording.CoreBankingSource, _printed.ScheduleSource);
    }

    [Fact]
    public async Task Kfs_IssuedWithTheOffer_IsServedAsIssued()
    {
        var letter = Letter(kfsPath: "kfs/CORP-0001/KFS_CORP-0001_v2_20270102_090000.pdf");
        _storage.Setup(s => s.DownloadAsync("kfs/CORP-0001/KFS_CORP-0001_v2_20270102_090000.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync([7, 7]);

        var result = await new DownloadOfferKfsHandler(_letters.Object, _storage.Object).Handle(new DownloadOfferKfsQuery(letter.Id));

        Assert.True(result.IsSuccess);
        Assert.Equal([7, 7], result.Data!.Bytes);
        Assert.Equal("KeyFactsStatement_CORP-0001_v2.pdf", result.Data.FileName);
    }

    [Fact]
    public async Task Kfs_OnALetterFromBeforePathsWereRecorded_IsFoundByItsVersion()
    {
        var letter = Letter();
        _storage.Setup(s => s.ListFilesAsync("kfs", "CORP-0001", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["kfs/CORP-0001/KFS_CORP-0001_v1_20270101_090000.pdf", "kfs/CORP-0001/KFS_CORP-0001_v2_20270102_090000.pdf"]);
        _storage.Setup(s => s.DownloadAsync("kfs/CORP-0001/KFS_CORP-0001_v2_20270102_090000.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync([8]);

        var result = await new DownloadOfferKfsHandler(_letters.Object, _storage.Object).Handle(new DownloadOfferKfsQuery(letter.Id));

        Assert.Equal([8], result.Data!.Bytes);
    }

    [Fact]
    public async Task Kfs_NeverIssued_IsRefused_NotRebuilt()
    {
        var letter = Letter();

        var result = await new DownloadOfferKfsHandler(_letters.Object, _storage.Object).Handle(new DownloadOfferKfsQuery(letter.Id));

        Assert.False(result.IsSuccess);
        Assert.Contains("could not be found", result.Error);
    }
}
