using CRMS.Application.Common;
using CRMS.Application.OfferLetter.Services;
using CRMS.Domain.Interfaces;
using Xunit;

namespace CRMS.Infrastructure.Tests.Corporate;

/// <summary>
/// Letters describe the repayment of the product core banking books, not a fixed "Monthly, Equal
/// Instalments (EMI)", and say when the schedule is the CRMS's estimate (CRMSQA#8). Behind
/// Servicing:ProductMethodWording, off by default.
/// </summary>
public class OfferWordingTests
{
    internal static FineractLoanProduct Product(int every = 1, string frequency = "Months",
        string amortization = "Equal installments", string interest = "Declining Balance") => new(
        Id: 42, Name: "Agri Term", ShortName: "AGT", Description: null, CurrencyCode: "NGN", CurrencySymbol: "N",
        MinPrincipal: 1, DefaultPrincipal: 1, MaxPrincipal: 1, DefaultInterestRatePerPeriod: 12,
        MinInterestRatePerPeriod: null, MaxInterestRatePerPeriod: null, AnnualInterestRate: 12,
        InterestRateFrequencyType: "Per year", DefaultNumberOfRepayments: 4, MinNumberOfRepayments: null,
        MaxNumberOfRepayments: null, RepaymentEvery: every, RepaymentFrequencyType: frequency,
        AmortizationType: amortization, InterestType: interest, TransactionProcessingStrategyId: 1,
        StartDate: null, CloseDate: null, IsActive: true);

    private static ProposedRepaymentSchedule Schedule(bool fromCoreBanking) => new(1, 0, 0, 1, [], fromCoreBanking);

    [Fact]
    public void Off_KeepsTheOldFixedWording()
    {
        var wording = OfferScheduleWording.For(new ServicingEstimateSettings(), Product(every: 3, interest: "Flat"), Schedule(false));

        Assert.Equal("Monthly", wording.RepaymentFrequency);
        Assert.Equal("Equal Installments (EMI)", wording.AmortizationMethod);
        Assert.Equal("InHouse", wording.ScheduleSource);
        Assert.Null(wording.EstimateNotice);
        Assert.Null(wording.KfsRepaymentFrequency);
    }

    [Fact]
    public void On_FollowsTheProduct()
    {
        var on = new ServicingEstimateSettings { ProductMethodWording = true };
        var wording = OfferScheduleWording.For(on, Product(every: 3, amortization: "Equal principal payments", interest: "Flat"), Schedule(true));

        Assert.Equal("Quarterly", wording.RepaymentFrequency);
        Assert.Equal("Equal principal repayments, flat interest on the amount borrowed", wording.AmortizationMethod);
        Assert.Equal("Core banking", wording.ScheduleSource);
        Assert.Null(wording.EstimateNotice);
        Assert.Equal("Quarterly", wording.KfsRepaymentFrequency);
    }

    [Fact]
    public void On_AnEstimateSaysSo()
    {
        var wording = OfferScheduleWording.For(new ServicingEstimateSettings { ProductMethodWording = true }, null, Schedule(false));

        Assert.Equal("CRMS estimate", wording.ScheduleSource);
        Assert.Equal(RepaymentMethodWording.EstimateNotice, wording.EstimateNotice);
        Assert.Contains("(estimate)", wording.AmortizationMethod);
    }

    [Theory]
    [InlineData(1, "Months", "Monthly")]
    [InlineData(2, "Months", "Every 2 months")]
    [InlineData(6, "Months", "Half-yearly")]
    [InlineData(12, "Months", "Yearly")]
    [InlineData(1, "Weeks", "Weekly")]
    [InlineData(2, "Weeks", "Fortnightly")]
    [InlineData(10, "Days", "Every 10 days")]
    public void Frequency_InPlainWords(int every, string unit, string expected) =>
        Assert.Equal(expected, RepaymentMethodWording.Frequency(Product(every: every, frequency: unit)));

    [Fact]
    public void Method_EqualInstalmentsOnTheReducingBalance() =>
        Assert.Equal("Equal instalments, interest on the reducing balance", RepaymentMethodWording.Method(Product()));

    [Fact]
    public void InterestBasis_IsPerRepaymentPeriod_NotDaily()
    {
        var text = RepaymentMethodWording.InterestBasis(12.5m);
        Assert.Equal("Interest is charged at 12.5% per annum for each repayment period.", text);
        Assert.DoesNotContain("daily", text);
    }
}
