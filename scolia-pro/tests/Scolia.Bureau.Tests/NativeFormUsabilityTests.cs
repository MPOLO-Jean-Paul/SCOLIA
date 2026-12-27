using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Tests;

/// <summary>Comportements communs du formulaire natif Windows, Android et iOS.</summary>
public sealed class NativeFormUsabilityTests
{
    [Fact]
    public void Inventaire_affiche_uniquement_les_champs_utiles_a_l_action()
    {
        var form = new FormViewModel("Inventaire");
        InventoryDialog.ConfigureSelection(form, "", [new("search", "Rechercher"), new("history", "Historique"), new("create", "Créer"), new("move", "Mouvement")], [new("a", "Article A"), new("b", "Article B")]);
        var action = form.Find("operation");
        Assert.Equal("search", action.Choice?.Value);
        Assert.True(form.Find("q").Visible);
        Assert.False(form.Find("article").Visible);
        Assert.True(form.Validate());
        action.Choice = action.Options[1];
        Assert.False(form.Find("q").Visible);
        Assert.True(form.Find("article").Visible);
        Assert.False(form.Validate());
        form.Find("article").Choice = form.Find("article").Options[0];
        Assert.True(form.Validate());
        action.Choice = action.Options[2];
        Assert.False(form.Find("article").Visible);
        Assert.True(form.Validate());
    }

    [Fact]
    public void Inscription_sans_promotion_explicitement_choisie_est_refusee()
    {
        var form = new FormViewModel("Inscription");
        var promotion = form.AddChoice("promotion", "Promotion",
            [new ChoiceItem("INF1", "Infirmière première année")], required: true);
        // Contrairement à un formulaire d'édition, l'inscription ne préremplit pas sa promotion.
        promotion.Choice = null;
        Assert.False(form.Validate());
        Assert.Equal("Champ obligatoire.", promotion.Error);
    }

    [Fact]
    public void Enseignant_ou_apprenant_n_est_jamais_choisi_automatiquement_parmi_plusieurs()
    {
        var form = new FormViewModel("Attribution");
        var selected = form.AddChoice("enseignant", "Enseignant",
        [
            new ChoiceItem("id1", "KABONGO Anne"),
            new ChoiceItem("id2", "MUKENDI Paul"),
        ], required: true);
        Assert.Null(selected.Choice);
        Assert.False(form.Validate());
        Assert.Equal("Champ obligatoire.", selected.Error);

        selected.Choice = selected.Options[1];
        Assert.True(form.Validate());
        Assert.Equal("id2", form.ChoiceValue("enseignant"));
    }

    [Fact]
    public void Une_valeur_existante_ou_un_choix_unique_reste_intuitif()
    {
        var options = new[]
        {
            new ChoiceItem("INF1", "Première année"),
            new ChoiceItem("INF2", "Deuxième année"),
        };
        var existing = new FormViewModel("Modifier");
        Assert.Equal("INF2", existing.AddChoice("promotion", "Promotion", options, "INF2", required: true).Choice?.Value);
        var only = new FormViewModel("Inscrire");
        Assert.Equal("INF1", only.AddChoice("promotion", "Promotion", [options[0]], required: true).Choice?.Value);
    }

    [Fact]
    public void Erreur_du_champ_obligatoire_disparait_quand_le_champ_est_corrige()
    {
        var form = new FormViewModel("Inscription");
        var name = form.Add("nom", "Nom", required: true);
        Assert.False(form.Validate());
        name.Text = "BANZA";
        Assert.Null(name.Error);
        Assert.True(form.Validate());
    }

    [Fact]
    public async Task Formulaire_occupe_ignore_double_validation_et_annulation()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var form = new FormViewModel("Paiement", onSubmit: async _ =>
        {
            count++;
            started.TrySetResult();
            await release.Task;
            return true;
        });
        form.Submit.Execute(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(form.Busy);
        form.Submit.Execute(null);
        form.Cancel.Execute(null);
        Assert.Equal(1, count);
        Assert.False(form.Completion.IsCompleted);
        release.TrySetResult();
        Assert.True(await form.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Les_champs_conditionnels_ne_bloquent_pas_un_autre_role_et_les_listes_vides_sont_explicites()
    {
        var form = new FormViewModel("Compte");
        var field = form.AddChoice("enseignant", "Fiche enseignant", [], required: true);
        Assert.False(field.HasOptions);
        Assert.Equal("Aucun choix disponible", field.ChoicePlaceholder);
        Assert.False(form.Validate());
        Assert.Contains("Aucun choix", field.Error);
        field.Visible = false;
        Assert.True(form.Validate());
        Assert.Null(field.Error);
        field.Visible = true;
        field.Options = [new ChoiceItem("id", "Enseignant de test")];
        Assert.True(field.HasOptions);
        Assert.Equal("Sélectionner…", field.ChoicePlaceholder);
        Assert.False(form.Validate());
        field.Choice = field.Options.Single();
        Assert.True(form.Validate());
    }

    [Fact]
    public void Fiches_de_compte_independantes_de_l_annee_et_sans_doublon_de_compte()
    {
        StaffDto Staff(Guid id, bool active, string nom) => new(id, "TEST", nom, "", "Anne", "F", "Enseignant",
            null, null, new DateOnly(2040, 1, 1), null, 0m, active);
        var libre = Staff(Guid.NewGuid(), true, "LIBRE");
        var dejaLie = Staff(Guid.NewGuid(), true, "OCCUPE");
        var ancien = Staff(Guid.NewGuid(), false, "INACTIF");
        var uid = Guid.NewGuid();
        var user = new UserDto(uid, "test", "Test", "Enseignant", "Enseignant", false, false, null, false, dejaLie.Id);
        var choices = UsersPage.EligibleTeacherChoices([libre, dejaLie, ancien], [user]);
        Assert.Equal(libre.Id.ToString(), Assert.Single(choices).Value);
        Assert.Contains(UsersPage.EligibleTeacherChoices([libre, dejaLie, ancien], [user], uid), c => c.Value == dejaLie.Id.ToString());
        Assert.Contains(UsersPage.EligibleTeacherChoices([ancien], [], uid, ancien.Id, true), c => c.Value == ancien.Id.ToString());
    }

    [Fact]
    public void Recherche_de_fiche_ignore_les_accents_et_combine_les_termes()
    {
        var choices = new[]
        {
            new ChoiceItem("1", "KABONGO Jérôme · Enseignant · ENS-101"),
            new ChoiceItem("2", "MULUMBA Angèle · Professeur · ENS-102"),
        };
        Assert.Equal("1", Assert.Single(UsersPage.FilterTeacherChoices(choices, "jerome ens-101")).Value);
        Assert.Equal("2", Assert.Single(UsersPage.FilterTeacherChoices(choices, "ANGELE professeur")).Value);
        Assert.Empty(UsersPage.FilterTeacherChoices(choices, "jerome 102"));
        Assert.True(choices.SequenceEqual(UsersPage.FilterTeacherChoices(choices, " ")));
    }
}
