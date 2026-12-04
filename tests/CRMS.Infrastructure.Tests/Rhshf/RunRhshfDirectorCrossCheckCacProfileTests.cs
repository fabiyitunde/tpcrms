using CRMS.Application.Rhshf.Commands;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Moq;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The Directors-tab cross-check already pays for a CAC lookup. Since 4 December 2026 it also keeps
/// that answer on the profile as the company profile (Cac* columns and the raw answer), so the Overview
/// card and the loan pack show the registry's picture of the company without a second charge.
/// </summary>
public class RunRhshfDirectorCrossCheckCacProfileTests
{
    private const string Reference = "RHSHF-2026-000777";

    private static RhshfCreditProfile Profile() => RhshfCreditProfile.Create(
        submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
        sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
        companyName: "TEST COMPANY LTD", rcNumber: "RC1234567", tin: "01234567-0001",
        boaAccountNumber: "0123456789", contactEmail: "fac@example.com", contactPhone: "+2348000000000",
        state: "Kano", lga: "Nassarawa", totalEopValue: 51_500_000m, currency: "NGN", farmerCount: 1200,
        callbackUrl: "https://portal.example.test/webhook",
        certifiedByAdmin: "admin@example.test", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
        eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;

    private static SmartComplyCacResult Cac() => new(
        "TEST COMPANY LTD", "RC1234567", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24", "1 TEST STREET", "IKEJA", "LAGOS",
        "test@example.com", "ACTIVE", null, null, 987654,
        [new SmartComplyCacDirector(1, "TEST", "ADA", null, "ADA TEST", "FEMALE", null, "NIGERIAN", "FARMER", null, null, null, null, null, null,
            "ACTIVE", true, false, "2015-07-24", "DIRECTOR", "ORDINARY", 600000, null, "NIGERIA")],
        Lga: "IKEJA", BranchAddress: "2 BRANCH ROAD");

    private static (RunRhshfDirectorCrossCheckHandler Handler, RhshfCreditProfile Profile, Mock<ISmartComplyProvider> SmartComply,
        Mock<IRhshfDirectorCrossCheckRepository> Snapshots, Mock<IUnitOfWork> Uow) Build()
    {
        var profile = Profile();
        var repo = new Mock<IRhshfCreditProfileRepository>();
        repo.Setup(r => r.GetByReferenceAsync(Reference, It.IsAny<CancellationToken>())).ReturnsAsync(profile);
        var smartComply = new Mock<ISmartComplyProvider>();
        var cbs = new Mock<ICoreBankingService>();
        cbs.Setup(c => c.GetCorporateInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<CorporateInfo>("No core-banking record in this test."));
        var snapshots = new Mock<IRhshfDirectorCrossCheckRepository>();
        snapshots.Setup(s => s.GetByProfileIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((RhshfDirectorCrossCheck?)null);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return (new RunRhshfDirectorCrossCheckHandler(repo.Object, smartComply.Object, cbs.Object, snapshots.Object, uow.Object),
            profile, smartComply, snapshots, uow);
    }

    [Fact]
    public async Task A_successful_lookup_saves_the_company_profile_and_the_raw_answer_beside_the_snapshot()
    {
        var (handler, profile, smartComply, snapshots, uow) = Build();
        smartComply.Setup(s => s.VerifyCacAdvancedAsync("RC1234567", "TEST COMPANY LTD", "RC", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Cac()));

        var result = await handler.Handle(new RunRhshfDirectorCrossCheckCommand(Reference, Guid.NewGuid()));

        Assert.True(result.IsSuccess);
        Assert.True(result.Data!.CacOk);
        Assert.Equal("ACTIVE", profile.CacStatus);
        Assert.Equal("PRIVATE_COMPANY_LIMITED_BY_SHARES", profile.CacEntityType);
        Assert.Equal("2015-07-24", profile.CacRegistrationDate);
        Assert.Equal(987654, profile.CacCompanyId);
        Assert.Equal("1 TEST STREET", profile.CacAddress);
        Assert.Equal("IKEJA", profile.CacCity);
        Assert.Equal("LAGOS", profile.CacState);
        Assert.NotNull(profile.CacFetchedAt);
        Assert.Contains("2 BRANCH ROAD", profile.CacRawJson);                  // the whole answer, not only the columns
        Assert.Contains("ADA TEST", profile.CacRawJson);
        snapshots.Verify(s => s.AddAsync(It.IsAny<RhshfDirectorCrossCheck>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        smartComply.Verify(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_failed_lookup_leaves_the_profile_untouched_but_still_saves_the_snapshot()
    {
        var (handler, profile, smartComply, snapshots, _) = Build();
        smartComply.Setup(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyCacResult>("Company not found"));

        var result = await handler.Handle(new RunRhshfDirectorCrossCheckCommand(Reference, Guid.NewGuid()));

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.CacOk);
        Assert.Equal("Company not found", result.Data.CacError);
        Assert.Null(profile.CacStatus);
        Assert.Null(profile.CacFetchedAt);
        Assert.Null(profile.CacRawJson);
        snapshots.Verify(s => s.AddAsync(It.IsAny<RhshfDirectorCrossCheck>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task The_directors_list_on_the_case_is_not_changed_by_the_lookup()
    {
        var (handler, profile, smartComply, _, _) = Build();
        smartComply.Setup(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Cac()));
        var before = profile.Directors.Count;

        await handler.Handle(new RunRhshfDirectorCrossCheckCommand(Reference, Guid.NewGuid()));

        Assert.Equal(before, profile.Directors.Count);
    }
}
