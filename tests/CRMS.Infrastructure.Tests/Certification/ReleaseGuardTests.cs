using CRMS.Application.Certification;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// CRMS-LR-020 DOD-16: the release guard (no production posting switch beyond shadow before G8, one phase at a time) fails safe. Production
/// is published by hand with a git-ignored settings file, so a missing key must leave the guard on, and nothing in configuration can turn
/// it off on a production host. TEST, which also runs as ASP.NET Production, names itself TEST to be allowed to turn it off.
/// </summary>
public class ReleaseGuardTests
{
    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "CRMS";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ReleaseControlSettings Build(string aspNet, string servicingEnvironment, string? production)
    {
        var values = new Dictionary<string, string?>();
        if (production is not null) values["Servicing:ReleaseControls:Production"] = production;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return ReleaseControlSetup.Build(config, new Host(aspNet), servicingEnvironment);
    }

    [Theory]
    // Production host: on whatever the configuration says, including a missing key and an explicit false.
    [InlineData("Production", "Production", null, true)]
    [InlineData("Production", "Production", "false", true)]
    [InlineData("Production", "PROD", "false", true)]
    [InlineData("Production", "Production", "true", true)]
    // TEST runs as ASP.NET Production but names itself TEST: on unless turned off explicitly.
    [InlineData("Production", "TEST", null, true)]
    [InlineData("Production", "TEST", "false", false)]
    // A developer's machine: on by default, off when its own settings say so.
    [InlineData("Development", "Development", null, true)]
    [InlineData("Development", "Development", "false", false)]
    public void DOD_16_the_release_guard_is_on_unless_turned_off_and_never_off_on_a_production_host(string aspNet, string servicingEnvironment,
        string? production, bool active)
    {
        var settings = Build(aspNet, servicingEnvironment, production);
        Assert.Equal(active, settings.Active);
        Assert.StartsWith(active ? "Release guard ACTIVE" : "Release guard OFF", settings.Describe());
    }

    [Fact]
    public void DOD_16_a_host_that_cannot_say_what_it_is_counts_as_production()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Servicing:ReleaseControls:Production"] = "false",
        }).Build();
        Assert.True(ReleaseControlSetup.Build(config, null, "Production").Active);
    }

    [Fact]
    public async Task DOD_16_on_a_production_host_a_switch_cannot_go_beyond_shadow_before_G8_even_with_the_key_set_false()
    {
        var h = await CertificationHarness.StartAsync();
        h.Settings.Production = false;
        h.Settings.HostIsProduction = true;

        var pilot = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF", new ActivationSettings(ActivationPhase.Shadow));
        Assert.True(pilot.IsSuccess, pilot.Error);
        Assert.True((await h.ApproveSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled)).IsSuccess);
        var beyond = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Pilot, FacilityScope: h.Posting.FacilityReference));
        Assert.False(beyond.IsSuccess);
        Assert.Contains("G8", beyond.Error);
    }
}
