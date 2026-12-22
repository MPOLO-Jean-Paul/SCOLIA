using System.Xml.Linq;
using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;
using Scolia.Domain.Cloud;

namespace Scolia.Bureau.Tests;

public sealed class AnonymousCodeAnnualTests
{
    [Fact]
    public void La_fiche_mobile_expose_la_gestion_annuelle_avec_action_visible()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Scolia.sln"))) dir = dir.Parent;
        var root = dir?.FullName ?? throw new DirectoryNotFoundException("Scolia.sln introuvable");
        var xml = XDocument.Load(Path.Combine(root, "src", "Scolia.Bureau", "Views", "StudentDetailView.axaml"));
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "Border" &&
            (string?)element.Attribute("IsVisible") == "{Binding CanManageAnonymousCode}");
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding ManageAnonymousCodeCommand}");
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") == "{Binding AnnualAnonymousCode}");
    }

    [Fact]
    public void La_regeneration_ne_peut_pas_etre_journalisee_hors_ligne()
    {
        var path = $"api/deliberation/codes/{Guid.NewGuid()}";
        Assert.False(ScoliaClient.Queueable(HttpMethod.Put, path));
        Assert.False(CloudOperationRules.Queueable("PUT", path));
        Assert.False(ScoliaClient.Queueable(HttpMethod.Post, "api/deliberation/codes/attribution"));
        Assert.False(CloudOperationRules.Queueable("POST", "api/deliberation/codes/attribution"));
    }
}
