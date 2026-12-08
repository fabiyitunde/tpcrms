using CRMS.Infrastructure;
using CRMS.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The data-protection key ring is kept in the database and shared by both hosts (AddCrmsDataProtection), so a link signed before
/// a restart or deploy, or by the other host, still verifies. Each "host" here is a fresh service provider over the same database.
/// </summary>
public class DataProtectionKeyRingTests
{
    private static ServiceProvider Host(string database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CRMSDbContext>(o => o.UseInMemoryDatabase(database));
        services.AddCrmsDataProtection();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_link_signed_before_a_restart_still_verifies_after_it_because_the_keys_are_in_the_database()
    {
        var database = "DataProtection_" + Guid.NewGuid();
        string token;
        using (var before = Host(database))
            token = before.GetRequiredService<IDataProtectionProvider>().CreateProtector("CRMS.PortalDocumentLinks")
                .Protect("FAC-STMT-0001|pdf");

        using var after = Host(database);
        var read = after.GetRequiredService<IDataProtectionProvider>().CreateProtector("CRMS.PortalDocumentLinks")
            .Unprotect(token);

        Assert.Equal("FAC-STMT-0001|pdf", read);
        await using var scope = after.CreateAsyncScope();
        Assert.NotEmpty(await scope.ServiceProvider.GetRequiredService<CRMSDbContext>().DataProtectionKeys.ToListAsync());
    }

    [Fact]
    public void Both_hosts_use_one_application_name_so_one_key_ring_serves_them()
    {
        var database = "DataProtection_" + Guid.NewGuid();
        using var api = Host(database);
        using var intranet = Host(database);
        var signed = api.GetRequiredService<IDataProtectionProvider>().CreateProtector("CRMS.DocumentLinks").Protect("doc");

        Assert.Equal("doc", intranet.GetRequiredService<IDataProtectionProvider>().CreateProtector("CRMS.DocumentLinks").Unprotect(signed));
        Assert.Equal("CRMS", DependencyInjection.DataProtectionApplicationName);
    }
}
