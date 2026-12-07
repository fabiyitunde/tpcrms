using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// CRMS-LR-004 DB-REQ and BR-006 on the EF model the migrations are generated from: every money column in
/// the servicing tables has explicit precision, a version number is unique per facility, a facility has one
/// active version, versions and amendments carry concurrency tokens and foreign keys, and nothing stores a
/// core banking balance as the CRMS's own authority. Whether MySQL enforces them under load is check H in
/// docs/loan-repayment/test-environment-checks.md.
/// </summary>
public class ScheduleDatabaseModelTests
{
    private static IModel Model() => FacilityTestCases.NewDb(nameof(ScheduleDatabaseModelTests)).Model;

    [Fact]
    public void BR_006_Every_servicing_money_column_has_explicit_precision()
    {
        var servicing = Model().GetEntityTypes().Where(t => t.ClrType.Namespace == typeof(CreditFacility).Namespace).ToList();
        Assert.Contains(servicing, t => t.ClrType == typeof(ScheduleVersion));
        var money = servicing.SelectMany(t => t.GetProperties()).Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(decimal)).ToList();
        Assert.NotEmpty(money);
        Assert.All(money, p =>
        {
            Assert.True(p.GetPrecision() is not null && p.GetScale() is not null, $"{p.DeclaringType.ClrType.Name}.{p.Name} has no explicit precision");
            Assert.True(p.GetScale() >= 2, $"{p.DeclaringType.ClrType.Name}.{p.Name} keeps fewer than 2 places");
        });
        Assert.DoesNotContain(servicing.SelectMany(t => t.GetProperties()),
            p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) is var c && (c == typeof(double) || c == typeof(float)));
    }

    [Fact]
    public void DB_REQ_Version_numbers_are_unique_per_facility_and_one_version_is_active()
    {
        var v = Model().FindEntityType(typeof(ScheduleVersion))!;
        Assert.Contains(v.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["FacilityId", "VersionNumber"]));
        Assert.Contains(v.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["ActiveFacilityKey"]));
        Assert.True(v.FindProperty(nameof(ScheduleVersion.RowVersion))!.IsConcurrencyToken);
        Assert.Contains(v.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(CreditFacility));

        var line = Model().FindEntityType(typeof(ScheduleVersionLine))!;
        Assert.Contains(line.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["ScheduleVersionId", "Period"]));
        Assert.Contains(line.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(ScheduleVersion));
    }

    [Fact]
    public void DB_REQ_Amendments_are_concurrency_checked_with_unique_references_and_numbered_steps()
    {
        var a = Model().FindEntityType(typeof(ScheduleAmendmentRequest))!;
        Assert.True(a.FindProperty(nameof(ScheduleAmendmentRequest.RowVersion))!.IsConcurrencyToken);
        Assert.Contains(a.GetIndexes(), i => i.IsUnique && i.Properties.Single().Name == nameof(ScheduleAmendmentRequest.Reference));
        Assert.Contains(a.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(CreditFacility));
        var step = Model().FindEntityType(typeof(ScheduleAmendmentStep))!;
        Assert.Contains(step.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["ScheduleAmendmentRequestId", "Sequence"]));
    }

    [Fact]
    public void DB_REQ_A_version_holds_core_bankings_schedule_not_a_balance_of_its_own()
    {
        var names = Model().FindEntityType(typeof(ScheduleVersion))!.GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Outstanding") || n.Contains("Paid") || n.Contains("Balance"));
    }

    [Fact]
    public void Enums_are_stored_by_name()
    {
        foreach (var type in new[] { typeof(ScheduleVersion), typeof(ScheduleAmendmentRequest), typeof(ScheduleAmendmentStep) })
            Assert.All(Model().FindEntityType(type)!.GetProperties().Where(p => p.ClrType.IsEnum),
                p => Assert.Equal(typeof(string), p.GetProviderClrType() ?? p.GetValueConverter()?.ProviderClrType));
    }
}
