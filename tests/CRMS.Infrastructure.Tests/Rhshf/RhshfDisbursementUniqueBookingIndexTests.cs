using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Configurations.Rhshf;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The database is what stops two officers recording the same RH-SHF booking twice (CRMSQA#7). The
/// in-memory provider enforces neither unique indexes nor computed columns, so this checks the model
/// the migration is generated from: a unique index on the case and the cycle of booked rows only.
/// </summary>
public class RhshfDisbursementUniqueBookingIndexTests
{
    private static Microsoft.EntityFrameworkCore.Metadata.IEntityType Disbursement()
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>()
            .UseInMemoryDatabase("RhshfDisbursementIndex_" + Guid.NewGuid())
            .Options;
        using var db = new CRMSDbContext(options);
        return db.Model.FindEntityType(typeof(RhshfDisbursement))!;
    }

    [Fact]
    public void BookedRows_AreUniquePerCaseAndCycle()
    {
        var index = Assert.Single(Disbursement().GetIndexes(), i => i.IsUnique);

        Assert.Equal(
            [nameof(RhshfDisbursement.RhshfCreditProfileId), RhshfDisbursementConfiguration.BookedCycleNumberColumn],
            index.Properties.Select(p => p.Name));
    }

    [Fact]
    public void BookedCycle_IsComputedFromStatus_SoFailedAttemptsCanRepeat()
    {
        var column = Disbursement().FindProperty(RhshfDisbursementConfiguration.BookedCycleNumberColumn)!;

        Assert.True(column.IsNullable);
        Assert.Equal("CASE WHEN `Status` = 'Booked' THEN `CycleNumber` END", column.GetComputedColumnSql());
        Assert.True(column.GetIsStored());
    }
}
