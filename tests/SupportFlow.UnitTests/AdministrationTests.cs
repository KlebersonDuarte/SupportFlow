using SupportFlow.Core;

namespace SupportFlow.UnitTests;

public class AdministrationTests
{
    [Theory]
    [InlineData(Role.Admin, AdminError.LastActiveAdmin)]
    [InlineData(Role.Technician, AdminError.TechnicianBusy)]
    public void Refused_deactivation_keeps_user_and_sessions_unchanged(Role role, AdminError error)
    {
        var user = new User { FullName = "Teste", Email = "user@example.com", Role = role };
        var before = user.UpdatedAt;
        Assert.Equal(error, user.SetActive(false, true, true, DateTime.UtcNow));
        Assert.True(user.IsActive);
        Assert.Equal(1, user.SecurityVersion);
        Assert.Equal(before, user.UpdatedAt);
    }

    [Fact]
    public void Only_an_actual_email_change_or_deactivation_revokes_sessions()
    {
        var user = new User { FullName = "Teste", Email = "user@example.com", Role = Role.Requester };
        var now = DateTime.UtcNow;
        user.Edit(new(" Novo nome ", " user@example.com "), now);
        Assert.Equal("Novo nome", user.FullName);
        Assert.Equal(1, user.SecurityVersion);
        user.Edit(new(null, "new@example.com"), now);
        Assert.Equal(2, user.SecurityVersion);
        Assert.Null(user.SetActive(false, false, false, now));
        Assert.Null(user.SetActive(false, false, false, now.AddDays(1)));
        Assert.Equal(now, user.UpdatedAt);
        Assert.Null(user.SetActive(true, false, false, now.AddDays(2)));
        Assert.Equal(3, user.SecurityVersion);
    }

    [Fact]
    public void Category_distinguishes_omitted_description_from_explicit_null()
    {
        var category = new Category { Name = "Rede", Description = "Wi-Fi" };
        var now = DateTime.UtcNow;
        category.Edit(new(" Redes ", false, null), now);
        Assert.Equal("Redes", category.Name);
        Assert.Equal("Wi-Fi", category.Description);
        category.Edit(new(null, true, null), now);
        Assert.Null(category.Description);
        category.SetActive(true, now.AddDays(1));
        Assert.Equal(now, category.UpdatedAt);
    }
}
