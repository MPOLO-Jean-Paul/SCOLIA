using System.Text.Json;
using System.Text.Json.Nodes;
using Scolia.Bureau.Api;
using Scolia.Bureau.Controls;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class SchoolArtProfileTests
{
    [Theory]
    [InlineData("Maternelle", "Vie scolaire", "school-04.jpg")]
    [InlineData("Primaire", "Vie scolaire", "school-01.jpg,school-03.jpg")]
    [InlineData("Secondaire", "Vie scolaire", "school-01.jpg,school-03.jpg")]
    [InlineData("ComplexeScolaire", "Vie scolaire", "school-01.jpg,school-03.jpg,school-04.jpg")]
    [InlineData("ItmIm", "Formation médicale", "nursing-class.jpg,nursing-lab.jpg,nursing-campus.jpg")]
    [InlineData("ItmIem", "Formation médicale", "nursing-class.jpg,nursing-lab.jpg,nursing-campus.jpg")]
    [InlineData("SuperieurLmd", "Vie universitaire", "school-02.jpg,graduates-campus.jpg")]
    public void Chaque_profil_a_seulement_ses_illustrations(string profile, string heading, string files)
    {
        var art = SchoolArtCatalog.For(profile);
        Assert.Equal(files.Split(','), art.Select(a => a.File));
        Assert.Equal(heading, SchoolArtCatalog.HeadingFor(profile));
        Assert.Equal(art[0], SchoolArtCatalog.PreviewFor(profile));
        Assert.All(art, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Caption));
            Assert.Equal("avares", SchoolArtCatalog.AssetUri(a).Scheme);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("itmim")]
    [InlineData("ItmIm ")]
    [InlineData("ITM/IEM")]
    [InlineData("inconnu")]
    public void Aucun_profil_implicite_ne_choisit_une_illustration(string? profile)
    {
        Assert.Empty(SchoolArtCatalog.For(profile));
        Assert.Null(SchoolArtCatalog.PreviewFor(profile));
        Assert.Equal(string.Empty, SchoolArtCatalog.HeadingFor(profile));
    }

    private static SessionDto SyntheticSession() => new(Guid.NewGuid(), "compte-test", "Compte test",
        "Secretariat", "Secrétariat", ["permission-test"], false, "Établissement fictif", null, null, "FC", "243");

    private static JsonObject Payload() => JsonSerializer.SerializeToNode(SyntheticSession(), Api.Json.Options)!.AsObject();

    [Theory]
    [InlineData("Maternelle", "Maternelle")]
    [InlineData("Primaire", "Primaire")]
    [InlineData("Secondaire", "Secondaire")]
    [InlineData("ComplexeScolaire", "ComplexeScolaire")]
    [InlineData("ItmIm", "ItmIm")]
    [InlineData("ItmIem", "ItmIm")]
    [InlineData("SuperieurLmd", "SuperieurLmd")]
    [InlineData("Inconnu", null)]
    [InlineData("primaire", null)]
    [InlineData(" Primaire", null)]
    [InlineData(null, null)]
    public void Profil_visuel_vient_seulement_du_champ_reseau_explicite(string? profile, string? expected)
    {
        var payload = Payload();
        payload["institutionType"] = profile;
        payload["illustrationInstitutionType"] = new JsonObject { ["injection"] = "ItmIm" };
        var result = Assert.IsType<SessionDto>(ScoliaClient.ReadSession(payload.ToJsonString()));
        Assert.Equal(expected, result.IllustrationInstitutionType);
        Assert.Equal(profile, result.InstitutionType);
        Assert.Equal("compte-test", result.UserName);
        Assert.Equal(["permission-test"], result.Permissions);
        Assert.Equal("Secretariat", result.Role);
    }

    [Fact]
    public void Serveur_ancien_ne_confirme_pas_le_defaut_metier_et_injection_reste_ignoree()
    {
        var payload = Payload();
        payload.Remove("institutionType");
        payload.Remove("illustrationInstitutionType");
        payload["IllustrationInstitutionType"] = "Primaire";
        var network = Assert.IsType<SessionDto>(ScoliaClient.ReadSession(payload.ToJsonString()));
        Assert.Equal("ItmIm", network.InstitutionType);
        Assert.Null(network.IllustrationInstitutionType);
        payload.Remove("IllustrationInstitutionType");
        var legacy = Assert.IsType<SessionDto>(JsonSerializer.Deserialize<SessionDto>(payload.ToJsonString(), Api.Json.Options));
        Assert.Equal("ItmIm", legacy.InstitutionType);
        Assert.Null(legacy.IllustrationInstitutionType);
    }

    [Fact]
    public void Deux_champs_profil_reseau_ambigus_ne_produisent_aucune_illustration()
    {
        var payload = Payload();
        payload["institutionType"] = "Primaire";
        // JsonObject utilise les options Web insensibles à la casse : ajouter
        // via son indexeur écraserait le premier champ au lieu de tester le doublon.
        var serialized = payload.ToJsonString();
        var raw = serialized[..^1] + ",\"InstitutionType\":\"Secondaire\"}";
        using var duplicate = JsonDocument.Parse(raw);
        Assert.Equal(2, duplicate.RootElement.EnumerateObject().Count(field =>
            string.Equals(field.Name, "institutionType", StringComparison.OrdinalIgnoreCase)));
        var result = Assert.IsType<SessionDto>(ScoliaClient.ReadSession(raw));
        Assert.Null(result.IllustrationInstitutionType);
    }

    [Fact]
    public void Meta_donnee_visuelle_persiste_par_session_et_ancien_compte_reste_neutre()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scolia-visual-session-" + Guid.NewGuid().ToString("N"));
        try
        {
            var uri = new Uri("http://scolia-profile-test:5080/");
            var store = new OfflineStore(uri, folder);
            var payload = Payload();
            payload["institutionType"] = "Primaire";
            var verified = Assert.IsType<SessionDto>(ScoliaClient.ReadSession(payload.ToJsonString()));
            var legacy = SyntheticSession() with { UserName = "ancien-test" };
            const string testPassword = "code-purement-synthetique";
            store.SaveCredential(verified.UserName, testPassword, verified);
            store.SaveCredential(legacy.UserName, testPassword, legacy);
            var reopened = new OfflineStore(uri, folder);
            var cached = Assert.IsType<SessionDto>(reopened.OfflineLogin(verified.UserName, testPassword));
            var old = Assert.IsType<SessionDto>(reopened.OfflineLogin(legacy.UserName, testPassword));
            Assert.Equal("Primaire", cached.IllustrationInstitutionType);
            Assert.Equal("ItmIm", old.InstitutionType);
            Assert.Null(old.IllustrationInstitutionType);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Primaire", "Primaire")]
    [InlineData("ItmIem", "ItmIm")]
    [InlineData("SuperieurLmd", "SuperieurLmd")]
    public void Installation_choisit_image_apres_selection_et_l_efface_au_retour(string selected, string canonical)
    {
        using var api = new ScoliaClient(new Uri("http://localhost:5080/"));
        var wizard = new SetupViewModel(new ShellViewModel(api, new Preferences()));
        var notifications = new List<string?>();
        wizard.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        Assert.Null(wizard.IllustrationInstitutionType);
        wizard.Step = 1; // une étape forcée ne confirme aucun choix utilisateur
        Assert.Null(wizard.IllustrationInstitutionType);
        wizard.Step = 0;
        wizard.SelectInstitution.Execute("inconnu");
        Assert.Null(wizard.IllustrationInstitutionType);
        wizard.SelectInstitution.Execute(selected);
        Assert.Equal(canonical, wizard.IllustrationInstitutionType);
        Assert.Contains(nameof(SetupViewModel.IllustrationInstitutionType), notifications);
        wizard.Step = 2;
        Assert.Equal(canonical, wizard.IllustrationInstitutionType);
        wizard.Back.Execute(null);
        Assert.Equal(canonical, wizard.IllustrationInstitutionType);
        wizard.Back.Execute(null);
        Assert.Null(wizard.IllustrationInstitutionType);
        wizard.SelectInstitution.Execute("Maternelle");
        Assert.Equal("Maternelle", wizard.IllustrationInstitutionType);
    }
}
