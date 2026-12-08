using CRMS.Domain.Constants;

namespace CRMS.Domain.Tests;

/// <summary>Admin > Users offers every staff role the catalogue holds (CRMS-LR-017 P-ROLES: the two portfolio roles included).</summary>
public class AdminAssignableRolesTests
{
    [Fact]
    public void P_ROLES_Admin_Users_offers_ProgrammeManager_and_RecoveryOfficer()
    {
        var offered = AdminAssignableRoles.All.Select(r => r.Value).ToList();
        Assert.Contains(Roles.ProgrammeManager, offered);
        Assert.Contains(Roles.RecoveryOfficer, offered);
    }

    [Fact]
    public void P_ROLES_every_catalogue_role_is_offered_unless_deliberately_left_off_and_nothing_else_is()
    {
        var offered = AdminAssignableRoles.All.Select(r => r.Value).ToHashSet(StringComparer.Ordinal);
        var expected = Roles.AllRoles.Except(AdminAssignableRoles.LeftOff, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(expected.Order(), offered.Order());
        Assert.Equal(AdminAssignableRoles.All.Length, offered.Count);
        Assert.DoesNotContain(Roles.BillingManager, offered);
        Assert.All(AdminAssignableRoles.All, r => Assert.False(string.IsNullOrWhiteSpace(r.Label)));
    }
}
