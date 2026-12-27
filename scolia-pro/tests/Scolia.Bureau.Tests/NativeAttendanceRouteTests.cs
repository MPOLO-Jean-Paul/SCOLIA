using System.Net.Http;
using System.Reflection;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Api;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class NativeAttendanceRouteTests
{
    [Theory]
    [InlineData("api/localisation/zone")]
    [InlineData("api/localisation/zone/test")]
    [InlineData("api/localisation/moi/test")]
    [InlineData("api/localisation/moi/signature/Entree")]
    [InlineData("api/localisation/moi/signature/Sortie")]
    public void Native_location_writes_are_never_queued_for_another_day(string path)
    {
        Assert.False(ScoliaClient.Queueable(HttpMethod.Post, path));
        Assert.False(ScoliaClient.Queueable(HttpMethod.Put, path));
    }
    [Theory]
    [InlineData("Secretariat", true)]
    [InlineData("Administrateur", true)]
    [InlineData("Direction", true)]
    [InlineData("Enseignant", false)]
    [InlineData("Comptabilite", false)]
    [InlineData("Promoteur", false)]
    public void Le_menu_et_le_raccourci_de_configuration_suivent_le_role_du_serveur(string role, bool authorized)
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:1/"));
        var shell = new ShellViewModel(api, new Preferences()) { Phone = true };
        // Même en présence d'un ancien tableau de permissions, le rôle doit correspondre au contrôle du serveur.
        var session = new SessionDto(Guid.NewGuid(), "recette", "Compte fictif", role, role,
            [Perm.SettingsWrite, Perm.StaffManage, Perm.StaffRead], false,
            "Établissement fictif", null, "2026-2027", "FC", "+243", PermissionPolicyVersion: 2);
        typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
        shell.RebuildRibbon();
        Assert.Equal(authorized, shell.CanAdministerAttendance);
        var panel = new NativeAttendanceViewModel(shell, administration: false, () => true);
        Assert.Equal(authorized, panel.ShowAdministrationShortcut);
        var finder = new PhoneSettingsSearchVm(shell) { Query = "geolocalisation" };
        Assert.Equal(authorized, finder.Results.Any(x => x.Title == "Localisation et présences"));
    }

}
